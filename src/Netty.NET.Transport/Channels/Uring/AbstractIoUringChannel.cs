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
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal abstract class AbstractIoUringChannel : AbstractChannel
{
    protected readonly Socket Socket;
    protected IIoRegistration Registration;
    private TaskCompletionSource _deregisterPromise;
    private short _opsId;
    private long _readId;
    private long _pollInId;
    private short _pollInData;
    private long _pollRdHupId;
    private short _pollRdHupData;
    private bool _rdHupReceived;
    private bool _cancelRead;
    private bool _readPending;
    private bool _inReadComplete;
    private bool _socketHasMoreData;
    private bool _delayedClose;
    private bool _readLoopStarted;

    protected AbstractIoUringChannel(IChannel parent, Socket socket, bool active, bool hasDisconnect = false)
        : base(parent, new ChannelMetadata(hasDisconnect, 16))
    {
        Socket = socket;
        SetActive(active);
    }

    protected static Socket NewDomainSocket()
    {
        IoUring.EnsureAvailability();
        return new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    }

    internal static Socket NewStreamSocket()
    {
        IoUring.EnsureAvailability();
        return NioSocketChannel.NewIpChannel(Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 :
            AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    }

    protected int Fd()
    {
        return (int)Socket.Handle;
    }

    protected short NextOpsId()
    {
        short id = unchecked(++_opsId);
        return id == 0 ? unchecked(++_opsId) : id;
    }

    protected override EndPoint LocalAddress0()
    {
        return AbstractNioChannel.Normalize(Socket.LocalEndPoint);
    }

    protected override EndPoint RemoteAddress0()
    {
        return AbstractNioChannel.Normalize(Socket.RemoteEndPoint);
    }

    protected override bool IsCompatible(IEventLoop loop)
    {
        return loop is IIoEventLoop ioLoop && ioLoop.IsCompatible(typeof(UringHandle));
    }

    protected override void DoRegister()
    {
        Registration = ((IIoEventLoop)EventLoop()).RegisterAsync(new UringHandle(this)).GetAwaiter().GetResult();
    }

    protected virtual bool IsReadMultishot => false;

    protected abstract bool IsPollInFirst();

    protected virtual bool AllowMultiShotPollIn()
    {
        return IoUring.IsPollAddMultishotEnabled();
    }

    protected abstract bool SocketIsEmpty(int flags);

    protected abstract long ScheduleRead0(bool first, bool socketIsEmpty);

    protected abstract void ReadComplete0(int result, int flags, short data, bool rearm);

    protected abstract byte ReadOp { get; }
    protected virtual bool InputClosed => false;
    protected virtual bool WritePending => false;
    protected bool Closing => _delayedClose || !IsOpen();

    protected override void DoBeginRead()
    {
        if (_readPending || InputClosed || Closing)
        {
            return;
        }

        _readPending = true;
        if (!_inReadComplete && IsActive())
        {
            DoBeginReadNow();
        }
    }

    private void DoBeginReadNow()
    {
        if (Registration == null || Closing || InputClosed || _readId != 0)
        {
            return;
        }

        if (!IsPollInFirst() || _socketHasMoreData)
        {
            ScheduleRead(true);
        }
        else if (_pollInId == 0)
        {
            int len = AllowMultiShotPollIn() ? Native.IORING_POLL_ADD_MULTI : 0;
            _pollInData = NextOpsId();
            if (_pollInData == _pollRdHupData)
            {
                _pollInData = NextOpsId();
            }

            _pollInId = Registration.Submit(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLIN, len, _pollInData));
        }
    }

    protected void SchedulePollRdHup()
    {
        _pollRdHupData = NextOpsId();
        _pollRdHupId = Registration.Submit(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLRDHUP, 0, _pollRdHupData));
    }

    private void PollRdHup(int result)
    {
        _pollRdHupId = 0;
        if (result == Native.ERRNO_ECANCELED_NEGATIVE || Closing || Registration == null)
        {
            return;
        }

        _rdHupReceived = true;
        if (IsActive() && _readId == 0)
        {
            ScheduleRead(true);
        }
    }

    private void PollIn(int result, bool more)
    {
        if (!more)
        {
            _pollInId = 0;
        }

        if (result == Native.ERRNO_ECANCELED_NEGATIVE || Closing || Registration == null)
        {
            return;
        }

        if (result < 0)
        {
            Pipeline().FireExceptionCaught(IoError("poll", result));
            _ = Close();
            return;
        }

        _socketHasMoreData = true;
        if (_readPending && _readId == 0 && !InputClosed)
        {
            ScheduleRead(true);
        }
    }

    protected void ScheduleRead(bool first)
    {
        if (Closing || InputClosed || Registration == null || _readId != 0)
        {
            return;
        }

        if (first || !_readLoopStarted)
        {
            RecvBufAllocHandle().Reset(Config());
            _readLoopStarted = true;
        }

        _readId = ScheduleRead0(first, !_socketHasMoreData);
    }

    protected bool ContinueReading()
    {
        var alloc = RecvBufAllocHandle();
        bool more = alloc is IRecvByteBufAllocator.IExtendedHandle extended
            ? extended.ContinueReading(() => alloc.LastBytesRead() > 0)
            : alloc.ContinueReading();
        return more || _rdHupReceived;
    }

    protected void FinishRead()
    {
        RecvBufAllocHandle().ReadComplete();
        _readLoopStarted = false;
        Pipeline().FireChannelReadComplete();
    }

    protected virtual bool HasMoreReads()
    {
        return false;
    }

    private void ReadComplete(IoUringIoEvent evt, bool more)
    {
        int result = evt.Res();
        int flags = evt.Flags();
        // A hard-linked receive batch has one terminal CQE per request, without F_MORE.
        bool last = !more && !HasMoreReads();
        bool pending = _readPending;
        bool multishot = IsReadMultishot;
        if (last)
        {
            _readId = 0;
            _cancelRead = false;
        }

        _readPending = false;
        _inReadComplete = true;
        try
        {
            _socketHasMoreData = IoUring.IsCqeFSockNonEmptySupported() &&
                (flags & Native.IORING_CQE_F_SOCK_NONEMPTY) != 0;
            ReadComplete0(result, flags, (short)evt.UserData(), last);
        }
        finally
        {
            _inReadComplete = false;
            if (!Closing && Registration != null && !InputClosed)
            {
                if (result == Native.ERRNO_ECANCELED_NEGATIVE)
                {
                    _readPending |= pending;
                }
                else if (multishot && more && !_readLoopStarted && !_readPending)
                {
                    CancelOutstandingReads();
                }

                if (_readPending && _readId == 0)
                {
                    DoBeginReadNow();
                }
                else if (more && !_readLoopStarted)
                {
                    RecvBufAllocHandle().Reset(Config());
                    _readLoopStarted = true;
                }
            }
        }
    }

    protected override void DoClearReadPending()
    {
        _readPending = false;
        CancelOutstandingReads();
    }

    protected virtual void CancelOutstandingReads()
    {
        if (_readId != 0 && !_cancelRead && Registration != null)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _readId, ReadOp));
            _cancelRead = true;
        }
    }

    protected virtual void CancelOutstandingWrites()
    {
    }

    private void CancelOps()
    {
        if (Registration == null)
        {
            return;
        }

        if (_pollRdHupId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _pollRdHupId, Native.IORING_OP_POLL_ADD));
            _pollRdHupId = 0;
        }

        if (_pollInId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _pollInId, Native.IORING_OP_POLL_ADD));
            _pollInId = 0;
        }

        CancelOutstandingReads();
        CancelOutstandingWrites();
    }

    protected internal override Task Close()
    {
        if (_delayedClose)
        {
            return CloseFuture();
        }

        CancelOps();
        if (_readId == 0 && !WritePending)
        {
            return base.Close();
        }

        _delayedClose = true;
        return CloseFuture();
    }

    protected override void DoClose()
    {
        Socket.Dispose();
    }

    protected internal override Task DeregisterTransportAsync()
    {
        if (_deregisterPromise != null)
        {
            return _deregisterPromise.Task;
        }

        if (!IsRegistered())
        {
            return Task.CompletedTask;
        }

        var promise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _deregisterPromise = promise;
        return Task.WhenAll(base.DeregisterTransportAsync(), promise.Task);
    }

    protected override void DoDeregister()
    {
        CancelOps();
        _readPending = false;
        _socketHasMoreData = false;
        var registration = Registration;
        Registration = null;
        registration?.Cancel();
    }

    protected virtual void ConnectComplete(int result)
    {
        throw new NotSupportedException();
    }

    protected virtual void PollOut(int result)
    {
        throw new NotSupportedException();
    }

    protected virtual void WriteComplete(IoUringIoEvent evt)
    {
        throw new NotSupportedException();
    }

    protected static IOException IoError(string operation, int result)
    {
        var cause = new Win32Exception(-result);
        return new IOException($"{operation}(..) failed with error({result}): {cause.Message}", cause);
    }

    protected virtual void Unregistered()
    {
    }

    private sealed class UringHandle(AbstractIoUringChannel channel) : IIoUringIoHandle
    {
        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            var evt = (IoUringIoEvent)ioEvent;
            bool more = (evt.Flags() & Native.IORING_CQE_F_MORE) != 0;
            try
            {
                if (evt.Opcode() == channel.ReadOp)
                {
                    channel.ReadComplete(evt, more);
                }
                else if (evt.Opcode() == Native.IORING_OP_POLL_ADD)
                {
                    if (evt.UserData() == 0)
                    {
                        channel.PollOut(evt.Res());
                    }
                    else if (evt.UserData() == channel._pollInData)
                    {
                        channel.PollIn(evt.Res(), more);
                    }
                    else if (evt.UserData() == channel._pollRdHupData)
                    {
                        channel.PollRdHup(evt.Res());
                    }
                }
                else if (evt.Opcode() == Native.IORING_OP_CONNECT ||
                         evt.Opcode() == Native.IORING_OP_SENDMSG && channel is IoUringSocketChannel)
                {
                    channel.ConnectComplete(evt.Res());
                }
                else if (evt.Opcode() is Native.IORING_OP_SEND or Native.IORING_OP_SENDMSG or Native.IORING_OP_WRITEV or
                         Native.IORING_OP_SEND_ZC or Native.IORING_OP_SENDMSG_ZC or Native.IORING_OP_SPLICE)
                {
                    channel.WriteComplete(evt);
                }
            }
            catch (Exception cause)
            {
                channel.Pipeline().FireExceptionCaught(cause);
                _ = channel.Close();
            }
            finally
            {
                if (channel._delayedClose && channel._readId == 0 && !channel.WritePending)
                {
                    channel.CloseNow();
                }
            }
        }

        public void Unregistered()
        {
            channel.Unregistered();
            var promise = channel._deregisterPromise;
            channel._deregisterPromise = null;
            promise?.TrySetResult();
        }

        public void Close()
        {
            _ = channel.Close();
        }
    }

    private void CloseNow()
    {
        _delayedClose = false;
        _ = base.Close();
    }
}
