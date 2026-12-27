/*
 * Copyright 2013 The Netty Project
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
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Udt.Nio;

internal abstract class AbstractNioUdtChannel : AbstractChannel, IUdtChannel, IIoHandle
{
    private IIoRegistration _registration;
    private NioIoOps _ops = NioIoOps.NONE;
    private TaskCompletionSource _connect;
    private readonly NioIoOps _readOp;

    protected AbstractNioUdtChannel(IChannel parent, TypeUdt type, KindUdt kind, SocketUdt socket = null)
        : base(parent, new ChannelMetadata(false))
    {
        TransportType = type;
        Socket = socket ?? SocketUdt.Open(type, kind);
        _readOp = kind == KindUdt.Acceptor ? NioIoOps.ACCEPT : NioIoOps.READ;
    }

    internal TypeUdt TransportType { get; }
    public SocketUdt Socket { get; }

    public override bool IsActive()
    {
        return IsOpen() && !Socket.IsClosed && SocketUdt.Active(Socket) != 0;
    }

    protected override EndPoint LocalAddress0()
    {
        return Socket.Address(false);
    }

    protected override EndPoint RemoteAddress0()
    {
        return Socket.Address(true);
    }

    protected override bool IsCompatible(IEventLoop loop)
    {
        return loop is IIoEventLoop ioLoop && ioLoop.IsCompatible(GetType());
    }

    protected override void DoRegister()
    {
        _registration = ((IIoEventLoop)EventLoop()).RegisterAsync((IIoHandle)this).GetAwaiter().GetResult();
        _registration.Submit(_ops);
    }

    protected override void DoDeregister()
    {
        _registration?.Cancel();
        _registration = null;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SocketUdt.Check(SocketUdt.Bind(Socket, SocketUdt.Serialize(address)));
        return Task.CompletedTask;
    }

    protected override async Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        await DoBindAsync(local ?? new IPEndPoint(IPAddress.Any, 0), cancellationToken);
        try
        {
            SocketUdt.Check(SocketUdt.Connect(Socket, SocketUdt.Serialize(remote)));
            if (!IsActive())
            {
                _connect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                AddAndSubmit(NioIoOps.CONNECT);
                int timeout = Config().GetConnectTimeoutMillis();
                await _connect.Task.WaitAsync(timeout == 0 ? Timeout.InfiniteTimeSpan :
                        TimeSpan.FromMilliseconds(timeout), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await OnLoopAsync(() => _ = Close()).ConfigureAwait(false);
            throw;
        }
    }

    protected void AddAndSubmit(NioIoOps ops)
    {
        _ops = _ops.With(ops);
        _registration?.Submit(_ops);
    }

    protected void RemoveAndSubmit(NioIoOps ops)
    {
        _ops = _ops.Without(ops);
        _registration?.Submit(_ops);
    }

    protected override void DoBeginRead()
    {
        AddAndSubmit(_readOp);
    }

    protected override void DoClearReadPending()
    {
        RemoveAndSubmit(_readOp);
    }

    protected abstract void ReadReady();

    void IIoHandle.Handle(IIoRegistration registration, IIoEvent ioEvent)
    {
        int ops = ((NioUdtIoHandler.Ready)ioEvent).Ops;
        try
        {
            if ((ops & 4) != 0)
            {
                throw new IOException("UDT connection failed.");
            }

            if ((ops & 2) != 0)
            {
                if (_connect != null)
                {
                    if (!IsActive())
                    {
                        throw new IOException("UDT connection did not complete.");
                    }

                    RemoveAndSubmit(NioIoOps.CONNECT);
                    _connect.TrySetResult();
                    _connect = null;
                }
                else
                {
                    RemoveAndSubmit(NioIoOps.WRITE);
                    Flush0();
                }
            }

            if ((ops & 1) != 0 && IsOpen())
            {
                if (!Config().IsAutoRead())
                {
                    RemoveAndSubmit(_readOp);
                }

                ReadReady();
            }
        }
        catch (Exception cause)
        {
            _connect?.TrySetException(cause);
            Pipeline().FireExceptionCaught(cause);
            _ = Close();
        }
    }

    void IIoHandle.Close()
    {
        _ = Close();
    }

    protected override void DoClose()
    {
        _connect?.TrySetException(new ClosedChannelException());
        _connect = null;
        _registration?.Cancel();
        Socket.Dispose();
    }
}
