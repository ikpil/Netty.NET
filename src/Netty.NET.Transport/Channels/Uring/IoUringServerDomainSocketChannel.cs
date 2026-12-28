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

using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringServerDomainSocketChannel : AbstractIoUringServerChannel, IServerChannel
{
    private UnixDomainSocketEndPoint _local;

    public IoUringServerDomainSocketChannel() : base(NewDomainSocket())
    {
    }

    protected override IChannelConfig NewConfig()
    {
        return new DefaultServerSocketChannelConfig(this, Socket);
    }

    protected override EndPoint LocalAddress0()
    {
        return _local;
    }

    protected override void DoClose()
    {
        base.DoClose();
        if (_local != null)
        {
            LinuxDomainSocket.DeleteDomainSocketFile(LinuxDomainSocket.Path(_local));
        }
    }

    protected override EndPoint RemoteAddress0()
    {
        return null;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint = (UnixDomainSocketEndPoint)address;
        LinuxDomainSocket.Bind(Socket, endpoint);
        _local = endpoint;
        Config().TryGetOption(ChannelOption.SO_BACKLOG, out int backlog);
        Socket.Listen(backlog);
        SetActive(true);
        return Task.CompletedTask;
    }

    protected override IChannel NewChildChannel(int fd)
    {
        var handle = new SafeSocketHandle(fd, true);
        try
        {
            return new IoUringDomainSocketChannel(this, new Socket(handle));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
