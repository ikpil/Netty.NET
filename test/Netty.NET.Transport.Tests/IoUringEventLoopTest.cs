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

using System;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringEventLoopTest : AbstractSingleThreadEventLoopTest
{
    private static readonly Action EMPTY_RUNNABLE = () =>
    {
    };

    protected virtual IIoHandlerFactory NewIoHandlerFactory()
    {
        return IoUringIoHandler.NewFactory();
    }

    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    protected override IEventLoopGroup NewEventLoopGroup()
    {
        LoadJNI();
        return new MultiThreadIoEventLoopGroup(1, NewIoHandlerFactory());
    }

    protected override IEventLoopGroup NewAutoScalingEventLoopGroup()
    {
        LoadJNI();
        return new MultiThreadIoEventLoopGroup(SCALING_MAX_THREADS, (Action<Action>)null, AUTO_SCALING_CHOOSER_FACTORY,
                IoUringIoHandler.NewFactory(new IoUringIoHandlerConfig().SetSingleIssuer(false)));
    }

    protected override IChannel NewChannel()
    {
        return new IoUringServerSocketChannel();
    }

    protected override Type ServerChannelClass()
    {
        return typeof(IoUringServerSocketChannel);
    }

    [Fact]
    public async Task TestSubmitMultipleTasksAndEnsureTheseAreExecuted()
    {
        var group = NewEventLoopGroup();
        try
        {
            var loop = group.Next();
            var token = TestContext.Current.CancellationToken;
            await loop.SubmitAsync(EMPTY_RUNNABLE, token);
            await loop.SubmitAsync(EMPTY_RUNNABLE, token);
            await loop.SubmitAsync(EMPTY_RUNNABLE, token);
            await loop.SubmitAsync(EMPTY_RUNNABLE, token);
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }

    [Fact]
    public async Task ShutdownNotSoGracefully()
    {
        var token = TestContext.Current.CancellationToken;
        for (int i = 0; i < 100; i++)
        {
            var group = NewEventLoopGroup();
            var latch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = group.Next().SubmitAsync(() => latch.SetResult(), token);
            await Task.WhenAny(latch.Task, Task.Delay(TimeSpan.FromSeconds(5), token));

            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero)
                    .WaitAsync(TimeSpan.FromMilliseconds(1500), token);
        }
    }

    [Fact]
    public async Task ShutsDownGracefully()
    {
        var group = NewEventLoopGroup();
        await group.ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1))
                .WaitAsync(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TestSchedule()
    {
        LoadJNI();
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            await group.Next().ScheduleAsync(EMPTY_RUNNABLE, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }
}
