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
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

// Keep internal until accepted sockets can use an io_uring child event loop.
internal sealed class IoUringServerSocketChannel : AbstractServerChannel
{
    private readonly Socket _socket;
    private IIoRegistration _registration;
    private ServerHandle _handle;
    private long _acceptId;
    private short _opsId;
    private ServerHandle _delayedClose;

    public IoUringServerSocketChannel()
    {
        IoUring.EnsureAvailability();
        _socket = NioSocketChannel.NewIpChannel(Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 :
            AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    }

    protected override IChannelConfig NewConfig()
    {
        return new DefaultServerSocketChannelConfig(this, _socket);
    }

    protected override EndPoint LocalAddress0()
    {
        return AbstractNioChannel.Normalize(_socket.LocalEndPoint);
    }

    protected override bool IsCompatible(IEventLoop loop)
    {
        return loop is IIoEventLoop ioLoop && ioLoop.IsCompatible(typeof(ServerHandle));
    }

    protected override void DoRegister()
    {
        _handle = new ServerHandle(this);
        _registration = ((IIoEventLoop)EventLoop()).RegisterAsync(_handle).GetAwaiter().GetResult();
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NioServerSocketChannel.Bind(_socket, address, Config());
        SetActive(true);
        return Task.CompletedTask;
    }

    protected override void DoBeginRead()
    {
        if (IsActive() && _delayedClose == null && _acceptId == 0 && _registration != null)
        {
            ScheduleRead0();
        }
    }

    private void ScheduleRead0()
    {
        short ioPrio = IoUring.IsAcceptMultishotEnabled() ? Native.IORING_ACCEPT_MULTISHOT : (short)0;
        // Socket(SafeSocketHandle) obtains the peer address from the accepted fd.
        var ops = IoUringIoOps.NewAccept((int)_socket.Handle, 0, 0, ioPrio, 0, 0, unchecked(++_opsId));
        _acceptId = _registration.Submit(ops);
    }

    private void CancelOutstandingReads()
    {
        if (_acceptId != 0)
        {
            _registration.Submit(IoUringIoOps.NewAsyncCancel(0, _acceptId, Native.IORING_OP_ACCEPT));
            _acceptId = 0;
        }
    }

    protected internal override Task Close()
    {
        if (_delayedClose != null)
        {
            return CloseFuture();
        }

        if (_acceptId == 0)
        {
            return base.Close();
        }

        CancelOutstandingReads();
        _delayedClose = _handle;
        return CloseFuture();
    }

    protected override void DoClose()
    {
        // SafeSocketHandle owns the fd. Only dispose it after the terminal accept CQE.
        _socket.Dispose();
    }

    protected override void DoDeregister()
    {
        CancelOutstandingReads();
        _registration?.Cancel();
        _registration = null;
        _handle = null;
    }

    private void ReadComplete(ServerHandle handle, IoUringIoEvent evt)
    {
        bool more = (evt.Flags() & Native.IORING_CQE_F_MORE) != 0;
        int result = evt.Res();
        if (handle != _handle || !IsOpen() || _delayedClose != null)
        {
            if (result >= 0)
            {
                new SafeSocketHandle(result, true).Dispose();
            }

            if (!more && handle == _delayedClose)
            {
                _delayedClose = null;
                _ = base.Close();
            }

            return;
        }

        if (!more)
        {
            _acceptId = 0;
        }

        if (result < 0)
        {
            Pipeline().FireExceptionCaught(new ChannelException(new Win32Exception(-result)));
            _ = Close();
            return;
        }

        var socketHandle = new SafeSocketHandle(result, true);
        NioSocketChannel child;
        try
        {
            child = new NioSocketChannel(this, new Socket(socketHandle));
        }
        catch
        {
            socketHandle.Dispose();
            throw;
        }

        Pipeline().FireChannelRead(child);
        Pipeline().FireChannelReadComplete();

        if (Config().IsAutoRead())
        {
            DoBeginRead();
        }
    }

    private sealed class ServerHandle(IoUringServerSocketChannel channel) : IIoUringIoHandle
    {
        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            var evt = (IoUringIoEvent)ioEvent;
            if (evt.Opcode() == Native.IORING_OP_ACCEPT)
            {
                channel.ReadComplete(this, evt);
            }
        }

        public void Close()
        {
            if (this == channel._handle)
            {
                _ = channel.Close();
            }
        }
    }
}
