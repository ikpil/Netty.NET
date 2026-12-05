/*
 * Copyright 2019 The Netty Project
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
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class NioEventLoopTest : AbstractSingleThreadEventLoopTest
{
    [Theory(Timeout = 10_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestRebuildSelector(bool throwDuringSelect)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IIoHandlerFactory factory = throwDuringSelect
            ? NioIoHandler.NewFactory(new FailingSelectStrategyFactory())
            : NioIoHandler.NewFactory();
        var loop = new TestEventLoop(factory);
        var channel = new NioServerSocketChannel();
        NioIoHandler handler = loop.NioHandler();
        NioIoHandler.SocketSelector original = handler.UnwrappedSelector();

        try
        {
            Assert.Equal(0, original.SelectNow());
            await loop.RegisterAsync(channel, cancellationToken);

            await loop.SubmitAsync(() =>
            {
                NioIoHandler.DefaultNioRegistration originalRegistration = null;
                if (!throwDuringSelect)
                {
                    Assert.Same(original, handler.UnwrappedSelector());
                    originalRegistration = Assert.Single(original.Keys());
                    handler.RebuildSelector0();
                }

                NioIoHandler.SocketSelector replacement = handler.UnwrappedSelector();
                Assert.NotSame(original, replacement);
                Assert.Equal(0, replacement.SelectNow());
                Assert.Throws<ObjectDisposedException>(() =>
                {
                    original.SelectNow();
                });

                NioIoHandler.DefaultNioRegistration registration = Assert.Single(replacement.Keys());
                if (originalRegistration != null)
                {
                    Assert.Same(originalRegistration, registration);
                }

                Assert.True(registration.IsValid());
                Assert.Same(loop, channel.EventLoop());
            }, cancellationToken);
        }
        finally
        {
            try
            {
                if (channel.IsRegistered())
                {
                    await channel.CloseAsync(CancellationToken.None);
                }
                else
                {
                    channel.CloseForcibly();
                }
            }
            finally
            {
                await loop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
            }
        }
    }

    [Fact(Timeout = 10_000)]
    public async Task TestSubmitMultipleTasksAndEnsureTheseAreExecuted()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            IEventLoop loop = group.Next();
            await loop.SubmitAsync(EmptyRunnable, cancellationToken);
            await loop.SubmitAsync(EmptyRunnable, cancellationToken);
            await loop.SubmitAsync(EmptyRunnable, cancellationToken);
            await loop.SubmitAsync(EmptyRunnable, cancellationToken);
        }
        finally
        {
            await group.ShutdownGracefullyAsync().WaitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task ShutdownNotSoGracefully()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        for (int i = 0; i < 100; i++)
        {
            var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

            try
            {
                await group.SubmitAsync(EmptyRunnable, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            }
            finally
            {
                await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero)
                    .WaitAsync(TimeSpan.FromMilliseconds(1500), cancellationToken);
            }
        }
    }

    [Fact]
    public async Task ShutsDownGracefully()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var quietPeriod = TimeSpan.FromMilliseconds(1);

        await group.ShutdownGracefullyAsync(quietPeriod, quietPeriod)
            .WaitAsync(TimeSpan.FromMilliseconds(1500), cancellationToken);
    }

    [Fact(Timeout = 10_000)]
    public async Task TestSchedule()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            IEventLoop loop = group.Next();
            await loop.ScheduleAsync(EmptyRunnable, TimeSpan.FromSeconds(1), cancellationToken);
        }
        finally
        {
            await group.ShutdownGracefullyAsync().WaitAsync(cancellationToken);
        }
    }

    private static void EmptyRunnable()
    {
    }

    // The source returns true because NioEventLoop overrides registeredChannelsIterator() with a selection-key
    // iterator. The replacement SingleThreadIoEventLoop does not override it, so in the pinned source it throws
    // UnsupportedOperationException from SingleThreadEventLoop, and the CLR port does the same.
    protected override bool SupportsChannelIteration()
    {
        return false;
    }

    protected override IEventLoopGroup NewEventLoopGroup()
    {
        return new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory());
    }

    protected override IEventLoopGroup NewAutoScalingEventLoopGroup()
    {
        return new MultiThreadIoEventLoopGroup(SCALING_MAX_THREADS, (Action<Action>) null, AUTO_SCALING_CHOOSER_FACTORY,
                                     NioIoHandler.NewFactory(DefaultSelectStrategyFactory.INSTANCE));
    }

    protected override IChannel NewChannel()
    {
        return new NioSocketChannel();
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    protected override Type ServerChannelClass()
    {
        return typeof(NioServerSocketChannel);
    }

    private sealed class TestEventLoop(IIoHandlerFactory factory)
        : SingleThreadIoEventLoop(null, new DefaultThreadFactory("nio-selector-test"), factory)
    {
        internal NioIoHandler NioHandler()
        {
            return (NioIoHandler)IoHandler();
        }
    }

    private sealed class FailingSelectStrategyFactory : ISelectStrategyFactory
    {
        public ISelectStrategy NewSelectStrategy()
        {
            return new FailingSelectStrategy();
        }
    }

    private sealed class FailingSelectStrategy : ISelectStrategy
    {
        private bool thrown;

        public int CalculateStrategy(Func<int> selectSupplier, bool hasTasks)
        {
            if (!thrown)
            {
                thrown = true;
                throw new IOException("Test selector failure.");
            }

            return DefaultSelectStrategy.INSTANCE.CalculateStrategy(selectSupplier, hasTasks);
        }
    }
}
