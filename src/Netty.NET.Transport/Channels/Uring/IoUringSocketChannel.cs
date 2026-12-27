/*
 * Copyright 2024 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringSocketChannel : AbstractIoUringStreamChannel, ISocketChannel
{
    private TaskCompletionSource _connectPromise;
    private long _connectId;
    private byte _connectOp;
    private GCHandle _remoteAddressMemory;
    private IPEndPoint _requestedRemoteAddress;
    private MsgHdrMemoryArray _headers;
    private ByteBuf _fastOpenData;
    private int _fastOpenBytes;

    public IoUringSocketChannel() : base(null, NewStreamSocket(), false)
    {
    }

    internal IoUringSocketChannel(IChannel parent, Socket socket) : base(parent, socket, true)
    {
    }

    protected override IChannelConfig NewConfig()
    {
        return new IoUringSocketChannelConfig(this, Socket);
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Socket.Bind(address);
        return Task.CompletedTask;
    }

    protected override EndPoint LocalAddress0()
    {
        // Native connect bypasses the System.Net.Sockets endpoint cache.
        return IsActive() ? AbstractNioChannel.Normalize(LinuxSocketOptions.GetLocalEndpoint(Socket)) : base.LocalAddress0();
    }

    protected override EndPoint RemoteAddress0()
    {
        return IsActive() && _requestedRemoteAddress != null
                ? AbstractNioChannel.Normalize(_requestedRemoteAddress) : base.RemoteAddress0();
    }

    protected override async Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Closing)
        {
            throw new ClosedChannelException();
        }

        if (IsActive())
        {
            throw new SocketException((int)SocketError.IsConnected);
        }

        if (_connectId != 0)
        {
            throw new SocketException((int)SocketError.AlreadyInProgress);
        }

        if (remote is not IPEndPoint address)
        {
            throw new NotSupportedException();
        }

        if (local != null)
        {
            Socket.Bind(local);
        }

        _requestedRemoteAddress = new IPEndPoint(address.Address, address.Port);
        if (IoUring.IsTcpFastOpenClientSideAvailable() &&
            Config().TryGetOption(ChannelOption.TCP_FASTOPEN_CONNECT, out bool fastOpen) && fastOpen)
        {
            OutboundBuffer().AddFlush();
            if (OutboundBuffer().Current() is ByteBuf initialData)
            {
                _fastOpenData = initialData;
                initialData.Retain();
            }
        }

        SubmitConnect();

        var promise = new TaskCompletionSource();
        _connectPromise = promise;
        using var timeout = new CancellationTokenSource();
        int timeoutMillis = Config().GetConnectTimeoutMillis();
        if (timeoutMillis > 0)
        {
            _ = EventLoop().ScheduleAsync(() =>
            {
                if (promise.TrySetException(new ConnectTimeoutException("connection timed out: " + remote)))
                {
                    _ = Close();
                }
            }, TimeSpan.FromMilliseconds(timeoutMillis), timeout.Token);
        }

        using var cancellation = cancellationToken.Register(() => ExecuteOnLoop(() =>
        {
            if (promise.TrySetCanceled(cancellationToken))
            {
                _ = Close();
            }
        }));

        try
        {
            await promise.Task.ConfigureAwait(false);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    private void SubmitConnect()
    {
        try
        {
            if (_fastOpenData != null)
            {
                _headers = new MsgHdrMemoryArray(1);
                MsgHdrMemory header = _headers.NextHdr();
                FillTFOInitData(header, _requestedRemoteAddress, _fastOpenData);
                SubmitConnect(IoUringIoOps.NewSendmsg(Fd(), 0, Native.MSG_FASTOPEN, header.Address(), NextOpsId()));
            }
            else
            {
                var bytes = new byte[MsgHdrMemory.SIZEOF_SOCKADDR_STORAGE];
                MsgHdrMemory.SetSocketAddress(Socket, _requestedRemoteAddress, bytes);
                _remoteAddressMemory = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                SubmitConnect(IoUringIoOps.NewConnect(Fd(), 0, _remoteAddressMemory.AddrOfPinnedObject(), NextOpsId()));
            }
        }
        finally
        {
            if (_connectId == 0)
            {
                FreeConnectMemory();
            }
        }
    }

    private void FillTFOInitData(MsgHdrMemory header, IPEndPoint remote, ByteBuf initialData)
    {
        if (initialData.TryGetReadOnlyMemory(initialData.ReaderIndex(), initialData.ReadableBytes(), out var memory) &&
            BufferMemoryLease.TryGetAddress(memory, out nint address))
        {
            header.Set(Socket, remote, address, initialData.ReadableBytes(), 0);
            return;
        }

        // Send any components that do not fit after connect.
        IovArray iov = Registration.Attachment<IoUringIoHandler>().IovArray();
        iov.Add(initialData, initialData.ReaderIndex(), initialData.ReadableBytes());
        header.SetWithIovArrayAddress(Socket, remote, iov.MemoryAddress(0), iov.Count(), 0);
    }

    private void SubmitConnect(IoUringIoOps ops)
    {
        _connectOp = ops.Opcode();
        _connectId = Registration.Submit(ops);
        if (_connectId == 0)
        {
            throw new ClosedChannelException();
        }
    }

    private void FreeConnectMemory()
    {
        if (_remoteAddressMemory.IsAllocated)
        {
            _remoteAddressMemory.Free();
        }

        _fastOpenBytes = 0;
        _headers?.Release();
        _headers = null;
        _fastOpenData?.Release();
        _fastOpenData = null;
    }

    protected override bool WritePending => _connectId != 0 || base.WritePending;

    protected override void CancelOutstandingWrites()
    {
        if (_connectId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _connectId, _connectOp));
            _connectPromise?.TrySetException(new ClosedChannelException());
        }

        base.CancelOutstandingWrites();
    }

    protected override void PollOut(int result)
    {
        if (_connectId == 0)
        {
            base.PollOut(result);
            return;
        }

        ConnectComplete(result);
    }

    private void RemoveFastOpenData()
    {
        int bytes = _fastOpenBytes;
        _fastOpenBytes = 0;
        if (bytes > 0 && IsActive() && ReferenceEquals(_fastOpenData, OutboundBuffer().Current()))
        {
            OutboundBuffer().RemoveBytes(bytes);
        }
    }

    protected override void DoShutdownOutput()
    {
        RemoveFastOpenData();
        base.DoShutdownOutput();
    }

    protected override void DoClose()
    {
        RemoveFastOpenData();
        base.DoClose();
    }

    protected override void Flush0()
    {
        if (_fastOpenData == null || !IsActive())
        {
            base.Flush0();
        }
    }

    protected override void ConnectComplete(int result)
    {
        _connectId = 0;
        var promise = _connectPromise;
        try
        {
            if (promise.Task.IsCompleted)
            {
                return;
            }

            if (_connectOp == Native.IORING_OP_SENDMSG && result is Native.ERRNO_EINPROGRESS_NEGATIVE or 0)
            {
                // No Fast Open cookie. Connect normally and send the initial data after activation.
                FreeConnectMemory();
                SubmitConnect();
                return;
            }

            if (_connectOp == Native.IORING_OP_POLL_ADD && result >= 0)
            {
                const int SO_ERROR = 4;
                result = -UnixSocketOptions.GetInt(Socket, LinuxSocketOptions.SolSocket, SO_ERROR);
            }

            if (result is Native.ERRNO_EINPROGRESS_NEGATIVE or Native.ERROR_EALREADY_NEGATIVE)
            {
                SubmitConnect(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
                return;
            }

            if (result < 0)
            {
                Marshal.SetLastPInvokeError(-result);
                throw new SocketException();
            }

            _fastOpenBytes = result;
            SetActive(true);
            SchedulePollRdHup();
            promise.TrySetResult();

            // Connect listeners may flush. Remove the bytes sent with the SYN before allowing another write.
            RemoveFastOpenData();
        }
        catch (Exception error)
        {
            if (!promise.TrySetException(AnnotateConnectException(error, _requestedRemoteAddress)))
            {
                throw;
            }
        }
        finally
        {
            if (_connectId == 0)
            {
                _connectPromise = null;
                FreeConnectMemory();
                if (IsActive() && !Closing)
                {
                    Flush0();
                }
            }
        }
    }
}
