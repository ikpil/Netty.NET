/*
 * Copyright 2011 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sctp;
using Netty.NET.Transport.Channels.Sctp.Nio;

namespace Netty.NET.Transport.Tests;

public abstract class SctpLimitStreamsTest
{
    [Fact(Timeout = 5000)]
    public async Task TestSctpInitMaxstreams()
    {
        Assert.SkipUnless(SctpTestUtil.IsSctpSupported(), "SCTP unavailable.");
        CancellationToken token = TestContext.Current.CancellationToken;
        IEventLoopGroup loop = NewEventLoopGroup();
        try
        {
            var serverBootstrap = new ServerBootstrap();
            serverBootstrap.Group(loop)
                    .ChannelFactory(ServerClass())
                    .Option(ChannelOption.SO_REUSEADDR, true)
                    .Option(SctpChannelOption.SCTP_INIT_MAXSTREAMS, InitMaxStreams.Create(1, 1))
                    .LocalAddress(0)
                    .ChildHandler(new ChannelInboundHandlerAdapter());

            var clientBootstrap = new Bootstrap()
                    .Group(loop)
                    .ChannelFactory(ClientClass())
                    .Option(SctpChannelOption.SCTP_INIT_MAXSTREAMS, InitMaxStreams.Create(112, 112))
                    .Handler(new ChannelInboundHandlerAdapter());

            IChannel serverChannel = await serverBootstrap.BindAsync(token);
            var clientChannel = (NioSctpChannel)await clientBootstrap.ConnectAsync(serverChannel.LocalAddress(), token);
            Assert.Equal(1, clientChannel.Association().MaxOutboundStreams());
            Assert.Equal(1, clientChannel.Association().MaxInboundStreams());
            await serverChannel.CloseAsync(token);
            await clientChannel.CloseAsync(token);
        }
        finally
        {
            _ = loop.ShutdownGracefullyAsync();
        }
    }

    protected abstract IEventLoopGroup NewEventLoopGroup();

    protected abstract Func<IChannel> ClientClass();

    protected abstract Func<IChannel> ServerClass();
}

public sealed class NioSctpLimitStreamsTest : SctpLimitStreamsTest
{
    protected override IEventLoopGroup NewEventLoopGroup()
    {
        return new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory());
    }

    protected override Func<IChannel> ClientClass()
    {
        return () => new NioSctpChannel();
    }

    protected override Func<IChannel> ServerClass()
    {
        return () => new NioSctpServerChannel();
    }
}

internal static class SctpTestUtil
{
    internal static bool IsSctpSupported()
    {
        try
        {
            using Socket channel = LinuxSctp.Open();
            return true;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
        catch (SocketException cause) when (cause.NativeErrorCode is 93 or 97)
        {
            return false;
        }
    }
}
