/*
 * Copyright 2015 The Netty Project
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
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using static Netty.NET.Transport.Tests.LinuxServerSocketConfigSourceTest;

namespace Netty.NET.Transport.Tests;

public class LinuxStreamSocketConfigSourceTest
{
    [Fact]
    public Task TestRandomTcpNotSentLowAt()
    {
        return WithChannel(channel =>
        {
            long expected = Random.Shared.NextInt64() & uint.MaxValue;

            try
            {
                Assert.True(channel.Config().SetOption(ChannelOption.TCP_NOTSENT_LOWAT, expected));
                Assert.Equal(expected, Get(channel.Config(), ChannelOption.TCP_NOTSENT_LOWAT));
            }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.ProtocolOption or SocketError.OperationNotSupported)
            {
                Assert.Skip("The kernel does not support TCP_NOTSENT_LOWAT.");
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task TestInvalidHighTcpNotSentLowAt()
    {
        return WithChannel(channel =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => channel.Config().SetOption(ChannelOption.TCP_NOTSENT_LOWAT, (long)uint.MaxValue + 1));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task TestInvalidLowTcpNotSentLowAt()
    {
        return WithChannel(channel =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => channel.Config().SetOption(ChannelOption.TCP_NOTSENT_LOWAT, -1L));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task TestTcpCork()
    {
        return WithChannel(channel =>
        {
            Assert.False(Get(channel.Config(), ChannelOption.TCP_CORK));
            Assert.True(channel.Config().SetOption(ChannelOption.TCP_CORK, false));
            Assert.False(Get(channel.Config(), ChannelOption.TCP_CORK));
            Assert.True(channel.Config().SetOption(ChannelOption.TCP_CORK, true));
            Assert.True(Get(channel.Config(), ChannelOption.TCP_CORK));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task TestTcpQickAck()
    {
        return WithChannel(channel =>
        {
            Assert.True(channel.Config().SetOption(ChannelOption.TCP_QUICKACK, false));
            Assert.False(Get(channel.Config(), ChannelOption.TCP_QUICKACK));
            Assert.True(channel.Config().SetOption(ChannelOption.TCP_QUICKACK, true));
            Assert.True(Get(channel.Config(), ChannelOption.TCP_QUICKACK));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task TestSetOptionWhenClosed()
    {
        return WithChannel(async channel =>
        {
            await channel.CloseAsync();
            var error = Assert.Throws<ChannelException>(() => channel.Config().SetOption(ChannelOption.SO_LINGER, 0));
            Assert.IsType<ObjectDisposedException>(error.InnerException);
        });
    }

    [Fact]
    public Task TestGetOptionWhenClosed()
    {
        return WithChannel(async channel =>
        {
            await channel.CloseAsync();
            var error = Assert.Throws<ChannelException>(() => channel.Config().TryGetOption(ChannelOption.SO_LINGER, out _));
            Assert.IsType<ObjectDisposedException>(error.InnerException);
        });
    }

    [Fact]
    public Task GetGetOptions()
    {
        return WithChannel(channel =>
        {
            Assert.NotEmpty(channel.Config().GetOptions());
            return Task.CompletedTask;
        });
    }

    private static async Task WithChannel(Func<IChannel, Task> assert)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Linux socket options require Linux.");
        }

        var loop = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            var channel = await new Bootstrap().Group(loop).ChannelFactory(static () => new NioSocketChannel())
                .Handler(new ChannelInboundHandlerAdapter()).BindAsync(new IPEndPoint(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, 0),
                    TestContext.Current.CancellationToken);
            await assert(channel);
        }
        finally
        {
            await loop.StopAsync();
        }
    }
}
