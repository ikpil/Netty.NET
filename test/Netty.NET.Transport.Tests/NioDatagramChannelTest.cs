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
public class NioDatagramChannelTest
{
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
    public void TestInvalidNioChannelOption()
    {
        var channel = new NioDatagramChannel(AddressFamily.InterNetwork);
        IChannelConfig config = channel.Config();

        try
        {
            Assert.False(config.SetOption(ChannelOption.TCP_NODELAY, true));
            Assert.False(config.TryGetOption(ChannelOption.TCP_NODELAY, out _));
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
    private sealed class DiscardHandler : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            // Discard
            ReferenceCountUtil.Release(msg);
        }
    }
}
