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
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Groups;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051
public class NioDatagramChannelTest : AbstractNioChannelTest<NioDatagramChannel, bool>
{
    protected override NioDatagramChannel NewNioChannel()
    {
        return new ProbeChannel();
    }

    protected override Socket JdkChannel(NioDatagramChannel channel)
    {
        return ((ProbeChannel)channel).NativeSocket();
    }

    protected override (ChannelOption<bool> Option, bool Value) NewInvalidOption()
    {
        return (ChannelOption.TCP_NODELAY, true);
    }

    private sealed class ProbeChannel : NioDatagramChannel
    {
        internal Socket NativeSocket()
        {
            return JavaChannel();
        }
    }

    [Fact]
    public void TestDefaultMaxMessagePerRead()
    {
        var channel = new NioDatagramChannel();

        try
        {
            var allocator = Assert.IsAssignableFrom<IMaxMessagesRecvByteBufAllocator>(channel.Config().GetRecvByteBufAllocator());
            Assert.Equal(16, allocator.MaxMessagesPerRead());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SocketProtocolFamily.Inet)]
    [InlineData(SocketProtocolFamily.Inet6)]
    public void TestNotActiveNoLocalRemoteAddress(SocketProtocolFamily? family)
    {
        if (family == SocketProtocolFamily.Inet6)
        {
            Assert.SkipUnless(Socket.OSSupportsIPv6, "IPv6 unavailable.");
        }

        var channel = family == null ? new NioDatagramChannel() : new NioDatagramChannel(family);

        try
        {
            Assert.False(channel.IsActive());
            Assert.Null(channel.LocalAddress());
            Assert.Null(channel.RemoteAddress());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestActiveHasLocalAddress()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var channel = new NioDatagramChannel(socket);

        try
        {
            Assert.True(channel.IsActive());
            var localAddress = Assert.IsType<IPEndPoint>(channel.LocalAddress());
            Assert.Equal(socket.LocalEndPoint, localAddress);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestIsActiveReflectsWrappedSocketState()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        var channel = new NioDatagramChannel(socket);

        try
        {
            Assert.False(channel.IsActive());

            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Assert.True(channel.IsActive());

            socket.Dispose();
            Assert.False(channel.IsActive());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task TestLocalAddressBeforeAndAfterBind()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            var registeredAddress = new TaskCompletionSource<EndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bootstrap = new Bootstrap().Group(group).Channel<NioDatagramChannel>()
                .LocalAddress(new IPEndPoint(IPAddress.Loopback, 0))
                .Handler(new LocalAddressOnRegistrationHandler(registeredAddress));
            IChannel channel = await bootstrap.BindAsync(cancellation);

            Assert.Null(await registeredAddress.Task.WaitAsync(cancellation));
            var localAddress = Assert.IsType<IPEndPoint>(channel.LocalAddress());
            Assert.NotEqual(0, localAddress.Port);

            await channel.CloseAsync();
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact]
    public void TestLoopbackModeDisabled()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        var channel = new NioDatagramChannel(socket);
        var config = (IDatagramChannelConfig)channel.Config();

        try
        {
            Assert.True(socket.MulticastLoopback);
            Assert.False(config.IsLoopbackModeDisabled());
            Assert.True(config.TryGetOption(ChannelOption.IP_MULTICAST_LOOP_DISABLED, out bool disabled));
            Assert.False(disabled);

            Assert.True(config.SetOption(ChannelOption.IP_MULTICAST_LOOP_DISABLED, true));
            Assert.False(socket.MulticastLoopback);
            Assert.True(config.IsLoopbackModeDisabled());
            Assert.True(config.TryGetOption(ChannelOption.IP_MULTICAST_LOOP_DISABLED, out disabled));
            Assert.True(disabled);

            config.SetLoopbackModeDisabled(false);
            Assert.True(socket.MulticastLoopback);
            Assert.False(config.IsLoopbackModeDisabled());
            Assert.True(config.TryGetOption(ChannelOption.IP_MULTICAST_LOOP_DISABLED, out disabled));
            Assert.False(disabled);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    /**
     * Test try to reproduce issue #1335
     */
    public async Task TestBindMultiple()
    {
        var channelGroup = new DefaultChannelGroup();
        var group = new MultiThreadIoEventLoopGroup(2, NioIoHandler.NewFactory());

        try
        {
            for (int i = 0; i < 100; i++)
            {
                var bootstrap = new Bootstrap().Group(group).Channel<NioDatagramChannel>()
                    .Option(ChannelOption.SO_BROADCAST, true).Handler(new DiscardHandler());
                IChannel channel = await bootstrap.BindAsync(new IPEndPoint(IPAddress.Any, 0));
                channelGroup.Add(channel);
            }

            Assert.Equal(100, channelGroup.Count);
        }
        finally
        {
            await channelGroup.CloseAsync();
            await group.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private sealed class LocalAddressOnRegistrationHandler(TaskCompletionSource<EndPoint> registeredAddress)
        : ChannelInboundHandlerAdapter
    {
        public override void ChannelRegistered(IChannelHandlerContext ctx)
        {
            registeredAddress.TrySetResult(ctx.Channel().LocalAddress());
            base.ChannelRegistered(ctx);
        }
    }

    private sealed class DiscardHandler : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            // Discard
            ReferenceCountUtil.Release(msg);
        }
    }
}
