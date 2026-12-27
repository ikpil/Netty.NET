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

internal sealed class IoUringServerSocketChannel : AbstractIoUringServerChannel, IServerSocketChannel
{
    public IoUringServerSocketChannel() : base(NewSocket())
    {
    }

    private static Socket NewSocket()
    {
        IoUring.EnsureAvailability();
        return NioSocketChannel.NewIpChannel(Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 :
            AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    }

    protected override IChannelConfig NewConfig()
    {
        return new DefaultServerSocketChannelConfig(this, Socket);
    }

    protected override EndPoint RemoteAddress0()
    {
        return null;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NioServerSocketChannel.Bind(Socket, address, Config());
        SetActive(true);
        return Task.CompletedTask;
    }

    protected override IChannel NewChildChannel(int fd)
    {
        var handle = new SafeSocketHandle(fd, true);
        try
        {
            return new IoUringSocketChannel(this, new Socket(handle));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
