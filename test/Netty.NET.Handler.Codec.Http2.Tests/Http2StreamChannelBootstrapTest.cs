/*
 * Copyright 2020 The Netty Project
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
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;
using static Netty.NET.Handler.Codec.Http2.Http2FrameCodecBuilder;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class Http2StreamChannelBootstrapTest
{

    private static readonly IInternalLogger logger =
            InternalLoggerFactory.GetInstance(typeof(Http2StreamChannelBootstrapTest));

    private volatile IChannel serverConnectedChannel;

    [Fact]
    public async Task TestStreamIsNotCreatedIfParentConnectionIsClosedConcurrently()
    {
        IEventLoopGroup group = null;
        IChannel serverChannel = null;
        IChannel clientChannel = null;

        try
        {
            CountdownEvent serverChannelLatch = new CountdownEvent(1);
            group = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());
            LocalAddress serverAddress = new LocalAddress(GetType().FullName);
            ServerBootstrap sb = new ServerBootstrap()
                    .Channel<LocalServerChannel>()
                    .Group(group)
                    .ChildHandler(new ActionChannelInitializer<IChannel>(ch =>
                    {
                        serverConnectedChannel = ch;
                        ch.Pipeline().AddLast(ForServer().Build(), NewMultiplexedHandler());
                        serverChannelLatch.Signal();
                    }));
            serverChannel = await sb.BindAsync(serverAddress, TestContext.Current.CancellationToken);

            Bootstrap cb = new Bootstrap()
                    .Channel<LocalChannel>()
                    .Group(group)
                    .Handler(new ActionChannelInitializer<IChannel>(ch =>
                    {
                        ch.Pipeline().AddLast(ForClient().Build(), NewMultiplexedHandler());
                    }));
            clientChannel = await cb.ConnectAsync(serverAddress, TestContext.Current.CancellationToken);
            Assert.True(serverChannelLatch.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));

            CountdownEvent closeLatch = new CountdownEvent(1);
            IChannel clientChannelToClose = clientChannel;
            group.Execute(() =>
            {
                try
                {
                    closeLatch.Wait();
                    clientChannelToClose.CloseAsync().GetAwaiter().GetResult();
                }
                catch (ThreadInterruptedException e)
                {
                    logger.Error(e);
                }
            });

            Http2StreamChannelBootstrap bootstrap = new Http2StreamChannelBootstrap(clientChannel);
            TaskCompletionSource<IHttp2StreamChannel> promise = new TaskCompletionSource<IHttp2StreamChannel>();
            _ = bootstrap.OpenAsync(promise);
            Assert.False(promise.Task.IsCompleted);
            closeLatch.Signal();

            await Assert.ThrowsAnyAsync<ClosedChannelException>(
                    () => promise.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        }
        finally
        {
            await SafeClose(clientChannel);
            await SafeClose(serverConnectedChannel);
            await SafeClose(serverChannel);

            if (group != null)
            {
                _ = group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(3));
            }
        }
    }

    private static Http2MultiplexHandler NewMultiplexedHandler()
    {
        return new Http2MultiplexHandler(new ActionChannelInitializer<IHttp2StreamChannel>(ch =>
        {
            // noop
        }));
    }

    // close().syncUninterruptibly() is awaiting the close Task, so the helper returns a Task.
    private static async Task SafeClose(IChannel channel)
    {
        if (channel != null)
        {
            try
            {
                await channel.CloseAsync();
            }
            catch (Exception e)
            {
                logger.Error(e);
            }
        }
    }

    [Fact]
    public void Open0FailsPromiseOnHttp2MultiplexHandlerError()
    {
        Mock<IChannel> channel = new Mock<IChannel>();
        Http2StreamChannelBootstrap bootstrap = new Http2StreamChannelBootstrap(channel.Object);

        Http2MultiplexHandler handler = new Http2MultiplexHandler(new Mock<IChannelHandler>().Object);
        Mock<IEventExecutor> executor = new Mock<IEventExecutor>();
        executor.Setup(e => e.InEventLoop()).Returns(true);
        Mock<IChannelHandlerContext> ctx = new Mock<IChannelHandlerContext>();
        ctx.Setup(c => c.Executor()).Returns(executor.Object);
        ctx.Setup(c => c.Handler()).Returns(handler);
        Mock<IChannelPipeline> pipeline = new Mock<IChannelPipeline>();
        pipeline.Setup(p => p.Context(typeof(Http2MultiplexHandler))).Returns(ctx.Object);
        channel.Setup(c => c.Pipeline()).Returns(pipeline.Object);

        TaskCompletionSource<IHttp2StreamChannel> promise = new TaskCompletionSource<IHttp2StreamChannel>();
        _ = bootstrap.OpenAsync(promise);
        Assert.True(promise.Task.IsCompleted);
        Assert.IsAssignableFrom<InvalidOperationException>(Http2CodecUtil.Cause(promise.Task));
    }
}
