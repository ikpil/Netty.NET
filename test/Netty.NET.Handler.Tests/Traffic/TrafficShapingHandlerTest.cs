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
using System.Text;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Traffic;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Local;

namespace Netty.NET.Handler.Tests.Traffic;

public class TrafficShapingHandlerTest : IClassFixture<TrafficShapingHandlerTest.AfterAll>
{

    private const long READ_LIMIT_BYTES_PER_SECOND = 1;
    private const long WRITE_LIMIT_BYTES_PER_SECOND = 1;
    private static readonly IEventExecutorGroup SES = new DefaultEventExecutor();
    private static readonly IEventLoopGroup GROUP = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());

    private static void Destroy()
    {
        _ = GROUP.ShutdownGracefullyAsync();
        _ = SES.ShutdownGracefullyAsync();
    }

    public sealed class AfterAll : IDisposable
    {
        public void Dispose()
        {
            Destroy();
        }
    }

    [Fact]
    public async Task TestHandlerRemove()
    {
        await TestHandlerRemove0(new ChannelTrafficShapingHandler(0, READ_LIMIT_BYTES_PER_SECOND));
        GlobalTrafficShapingHandler trafficHandler1 =
                new GlobalTrafficShapingHandler(SES, 0, READ_LIMIT_BYTES_PER_SECOND);

        try
        {
            await TestHandlerRemove0(trafficHandler1);
        }
        finally
        {
            trafficHandler1.Release();
        }

        GlobalChannelTrafficShapingHandler trafficHandler2 =
                new GlobalChannelTrafficShapingHandler(SES, 0,
                        READ_LIMIT_BYTES_PER_SECOND, 0, READ_LIMIT_BYTES_PER_SECOND);

        try
        {
            await TestHandlerRemove0(trafficHandler2);
        }
        finally
        {
            trafficHandler2.Release();
        }
    }

    [Fact]
    public void TestQueuedWritesReleasedAndFailedOnClose()
    {
        TestQueuedWritesReleasedAndFailedOnClose0(new ChannelTrafficShapingHandler(
                WRITE_LIMIT_BYTES_PER_SECOND, 0, 0));

        GlobalTrafficShapingHandler trafficHandler1 =
                new GlobalTrafficShapingHandler(SES, WRITE_LIMIT_BYTES_PER_SECOND, 0, 0);

        try
        {
            TestQueuedWritesReleasedAndFailedOnClose0(trafficHandler1);
        }
        finally
        {
            trafficHandler1.Release();
        }

        GlobalChannelTrafficShapingHandler trafficHandler2 =
                new GlobalChannelTrafficShapingHandler(SES, WRITE_LIMIT_BYTES_PER_SECOND, 0,
                        WRITE_LIMIT_BYTES_PER_SECOND, 0, 0);

        try
        {
            TestQueuedWritesReleasedAndFailedOnClose0(trafficHandler2);
        }
        finally
        {
            trafficHandler2.Release();
        }
    }

    private static void TestQueuedWritesReleasedAndFailedOnClose0(AbstractTrafficShapingHandler trafficHandler)
    {
        EmbeddedChannel ch = new EmbeddedChannel(trafficHandler);
        IByteBufHolder holder = new DefaultByteBufHolder(Unpooled.Buffer(64).WriteZero(64));
        Task promise = ch.WriteOneOutboundAsync(holder);

        Assert.False(promise.IsCompleted);
        Assert.Null(ch.ReadOutbound());
        Assert.Equal(1, holder.RefCnt());

        ch.CloseAsync().GetAwaiter().GetResult();
        Assert.Equal(0, holder.RefCnt());
        Assert.True(promise.IsCompleted);
        Assert.IsAssignableFrom<ClosedChannelException>(promise.Exception?.InnerException);
        Assert.False(ch.FinishAndReleaseAll());
    }

    [Fact]
    public async Task TestChannelsWithCollidingHashCodesDoNotShareState()
    {
        DefaultEventExecutor executor = new DefaultEventExecutor();
        try
        {
            GlobalTrafficShapingHandler handler1 = new GlobalTrafficShapingHandler(executor, 100, 0, 1000, 500);
            try
            {
                await TestChannelsWithCollidingHashCodesDoNotShareState0(handler1, handler1.QueuesSize, () =>
                {
                });
            }
            finally
            {
                handler1.Release();
            }

            GlobalChannelTrafficShapingHandler handler2 =
                    new GlobalChannelTrafficShapingHandler(executor, 100, 0, 100, 0, 1000, 500);
            try
            {
                await TestChannelsWithCollidingHashCodesDoNotShareState0(handler2, handler2.QueuesSize,
                        () => Assert.Equal(2, handler2.ChannelTrafficCounters().Count));
            }
            finally
            {
                handler2.Release();
            }
        }
        finally
        {
            await executor.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }
    }

    private static async Task TestChannelsWithCollidingHashCodesDoNotShareState0(
            AbstractTrafficShapingHandler handler, Func<long> queuesSize, Action perChannelCheck)
    {
        EmbeddedChannel a = new EmbeddedChannel(new CollidingChannelId("A"), handler);
        EmbeddedChannel b = new EmbeddedChannel(new CollidingChannelId("B"), handler);
        try
        {
            perChannelCheck();
            Task writeOnB = b.WriteAndFlushAsync(Unpooled.WrappedBuffer(new byte[1000]),
                    TestContext.Current.CancellationToken);
            Assert.False(writeOnB.IsCompleted);

            await a.CloseAsync(TestContext.Current.CancellationToken);
            Assert.True(b.IsActive());
            Assert.Null(writeOnB.Exception);
            Assert.False(writeOnB.IsCanceled);
            Assert.Equal(1000L, queuesSize());
        }
        finally
        {
            a.FinishAndReleaseAll();
            b.FinishAndReleaseAll();
        }
    }

    // A fixed hash models distinct default channel IDs whose 32-bit hashes collide.
    private sealed class CollidingChannelId : IChannelId
    {
        private readonly string name;

        public CollidingChannelId(string name)
        {
            this.name = name;
        }

        public string AsShortText()
        {
            return name;
        }

        public string AsLongText()
        {
            return name;
        }

        public int CompareTo(IChannelId other)
        {
            return string.CompareOrdinal(name, other.AsLongText());
        }

        public override int GetHashCode()
        {
            return 42;
        }

        public override bool Equals(object obj)
        {
            return obj is CollidingChannelId other && other.name == name;
        }
    }

    private async Task TestHandlerRemove0(AbstractTrafficShapingHandler trafficHandler)
    {
        IChannel svrChannel = null;
        IChannel ch = null;

        try
        {
            ServerBootstrap serverBootstrap = new ServerBootstrap();
            serverBootstrap.Channel<LocalServerChannel>().Group(GROUP)
                    .ChildHandler(new EchoInitializer());
            LocalAddress svrAddr = new LocalAddress(typeof(TrafficShapingHandlerTest));
            svrChannel = await serverBootstrap.BindAsync(svrAddr);
            Bootstrap bootstrap = new Bootstrap();
            bootstrap.Channel<LocalChannel>().Group(GROUP).Handler(new TrafficShapingInitializer(trafficHandler));
            ch = await bootstrap.ConnectAsync(svrAddr);
            IAttribute<Action> attr = ch.Attr(AbstractTrafficShapingHandler.REOPEN_TASK);
            Assert.Null(attr.Get());
            _ = ch.WriteAndFlushAsync(Unpooled.WrappedBuffer(Encoding.UTF8.GetBytes("foo")));
            await ch.WriteAndFlushAsync(Unpooled.WrappedBuffer(Encoding.UTF8.GetBytes("bar")));
            Assert.NotNull(attr.Get());
            IChannel clientChannel = ch;
            await ch.EventLoop().SubmitAsync(() => clientChannel.Pipeline().Remove("traffic-shaping"));
            //the attribute--reopen task must be released.
            Assert.Null(attr.Get());
        }
        finally
        {
            if (ch != null)
            {
                await ch.CloseAsync();
            }

            if (svrChannel != null)
            {
                await svrChannel.CloseAsync();
            }
        }
    }

    private sealed class EchoInitializer : ChannelInitializer<IChannel>
    {
        protected override void InitChannel(IChannel ch)
        {
            ch.Pipeline().AddLast(new EchoHandler());
        }
    }

    private sealed class EchoHandler : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            _ = ctx.WriteAndFlushAsync(msg);
        }
    }

    private sealed class TrafficShapingInitializer : ChannelInitializer<IChannel>
    {
        private readonly AbstractTrafficShapingHandler trafficHandler;

        internal TrafficShapingInitializer(AbstractTrafficShapingHandler trafficHandler)
        {
            this.trafficHandler = trafficHandler;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Pipeline().AddLast("traffic-shaping", trafficHandler);
        }
    }

}
