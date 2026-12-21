/*
 * Copyright 2014 The Netty Project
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
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Transport.Tests;

// EmbeddedChannelTest.java: native Task completion replaces Future listeners and explicit promises.
// CLR TimeSpan has 100 ns resolution, so the two 1 ns boundary tests use one CLR tick while retaining
// the exact-before/exact-at deadline assertions. No elapsed-time assertion is removed.
#pragma warning disable xUnit1051, xUnit1069 // Original manually driven event-loop operations use their own lifecycle cancellation.
public class EmbeddedChannelTest
{
    [Fact]
    public void TestParent()
    {
        var parent = new EmbeddedChannel();
        var channel = new EmbeddedChannel(parent, new CustomChannelId(1), true, false);
        Assert.Same(parent, channel.Parent());
        Assert.Null(parent.Parent());
        Assert.False(channel.Finish());
        Assert.False(parent.Finish());
    }

    [Fact]
    public void TestNotRegistered()
    {
        var channel = new EmbeddedChannel(false, false);
        Assert.False(channel.IsRegistered());
        channel.Register();
        Assert.True(channel.IsRegistered());
        Assert.False(channel.Finish());
    }

    [Fact]
    public void TestRegistered()
    {
        var channel = new EmbeddedChannel(true, false);
        Assert.True(channel.IsRegistered());
        Assert.Throws<InvalidOperationException>(channel.Register);
        Assert.False(channel.Finish());
    }

    [Fact(Timeout = 2000)]
    public async Task PromiseDoesNotInfiniteLoop()
    {
        var channel = new EmbeddedChannel();
        Task listener = channel.CloseFuture().ContinueWith(_ => channel.CloseAsync(),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        await channel.CloseAsync();
        await listener;
    }

    [Fact]
    public void TestConstructWithChannelInitializer()
    {
        object first = 1, second = 2;
        var handler = new InboundActions { ReadAction = (ctx, _) =>
        {
            ctx.FireChannelRead(first);
            ctx.FireChannelRead(second);
        }
        };
        var channel = new EmbeddedChannel(new ActionChannelInitializer<IChannel>(ch => ch.Pipeline().AddLast(handler)));
        Assert.Same(handler, channel.Pipeline().FirstContext().Handler());
        Assert.True(channel.WriteInbound(3));
        Assert.True(channel.Finish());
        Assert.Same(first, channel.ReadInbound());
        Assert.Same(second, channel.ReadInbound());
        Assert.Null(channel.ReadInbound());
    }

    [Fact]
    public async Task TestScheduling()
    {
        var channel = new EmbeddedChannel(new ChannelInboundHandlerAdapter());
        using var latch = new CountdownEvent(2);
        Task future = channel.EventLoop().ScheduleAsync(() => latch.Signal(), TimeSpan.FromSeconds(1));
        Task listener = future.ContinueWith(_ => latch.Signal(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        long next = channel.RunScheduledPendingTasks();
        Assert.True(next > 0);
        // Sleep for the nanoseconds but also give extra 50ms as the clock my not be very precise and so fail the test
        // otherwise.
        await Task.Delay(TimeSpan.FromMilliseconds(next / 1_000_000 + 50), TestContext.Current.CancellationToken);
        Assert.Equal(-1, channel.RunScheduledPendingTasks());
        Assert.True(latch.Wait(TimeSpan.FromSeconds(3)));
        await listener;
    }

    [Fact]
    public void TestScheduledCancelled()
    {
        var channel = new EmbeddedChannel(new ChannelInboundHandlerAdapter());
        Task future = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromDays(1));
        channel.Finish();
        Assert.True(future.IsCanceled);
    }

    [Fact(Timeout = 3000)]
    public void TestHandlerAddedExecutedInEventLoop()
    {
        using var latch = new CountdownEvent(1);
        Exception error = null;
        var handler = new AddedHandler(ctx =>
        {
            try
            {
                Assert.True(ctx.Executor().InEventLoop());
            }
            catch (Exception cause)
            {
                error = cause;
            }
            finally
            {
                latch.Signal();
            }
        });
        var channel = new EmbeddedChannel(handler);
        Assert.False(channel.Finish());
        Assert.True(latch.Wait(TimeSpan.FromSeconds(3)));

        if (error != null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    [Fact]
    public void TestConstructWithOutHandler()
    {
        var channel = new EmbeddedChannel();
        object input = 1, output = 2;
        Assert.True(channel.WriteInbound(input));
        Assert.True(channel.WriteOutbound(output));
        Assert.True(channel.Finish());
        Assert.Same(input, channel.ReadInbound());
        Assert.Null(channel.ReadInbound());
        Assert.Same(output, channel.ReadOutbound());
        Assert.Null(channel.ReadOutbound());
    }

    [Fact]
    public void TestConstructWithChannelId()
    {
        var id = new CustomChannelId(1);
        var channel = new EmbeddedChannel(id);
        Assert.Same(id, channel.Id());
    }

    // See https://github.com/netty/netty/issues/4316.
    [Fact(Timeout = 2000)]
    public async Task TestFireChannelInactiveAndUnregisteredOnClose()
    {
        // Explicit ChannelPromise overloads collapse into the native Task-returning operation.
        await TestFireChannelInactiveAndUnregistered(ch => ch.CloseAsync());
        await TestFireChannelInactiveAndUnregistered(ch => ch.CloseAsync(CancellationToken.None));
    }

    [Fact(Timeout = 2000)]
    public async Task TestFireChannelInactiveAndUnregisteredOnDisconnect()
    {
        await TestFireChannelInactiveAndUnregistered(ch => ch.DisconnectAsync());
        await TestFireChannelInactiveAndUnregistered(ch => ch.DisconnectAsync(CancellationToken.None));
    }

    private static async Task TestFireChannelInactiveAndUnregistered(Func<IChannel, Task> action)
    {
        using var latch = new CountdownEvent(3);
        var channel = new EmbeddedChannel(new InboundActions
        {
            Inactive = ctx =>
            {
                latch.Signal();
                ctx.Executor().Execute(() =>
            {
                // Should be executed.
                latch.Signal();
            });
            },
            Unregistered = _ => latch.Signal()
        });
        await action(channel);
        Assert.True(latch.Wait(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task TestHasDisconnect()
    {
        var handler = new EventOutboundHandler();
        var channel = new EmbeddedChannel(true, handler);
        await channel.DisconnectAsync();
        await channel.CloseAsync();
        Assert.Equal(EventOutboundHandler.DISCONNECT, handler.PollEvent());
        Assert.Equal(EventOutboundHandler.CLOSE, handler.PollEvent());
        Assert.Null(handler.PollEvent());
    }

    [Fact]
    public async Task TestHasNoDisconnect()
    {
        var handler = new EventOutboundHandler();
        var channel = new EmbeddedChannel(false, handler);
        await channel.DisconnectAsync();
        await channel.CloseAsync();
        Assert.Equal(EventOutboundHandler.CLOSE, handler.PollEvent());
        Assert.Equal(EventOutboundHandler.CLOSE, handler.PollEvent());
        Assert.Null(handler.PollEvent());
    }

    [Fact]
    public async Task TestHasNoDisconnectSkipDisconnect()
    {
        var channel = new EmbeddedChannel(false, new FailingCloseHandler());
        await Assert.ThrowsAsync<Exception>(() => channel.DisconnectAsync());
    }

    [Fact]
    public void TestFinishAndReleaseAll()
    {
        var input = Unpooled.Buffer();
        var output = Unpooled.Buffer();

        try
        {
            var channel = new EmbeddedChannel();
            Assert.True(channel.WriteInbound(input));
            Assert.Equal(1, input.RefCnt());
            Assert.True(channel.WriteOutbound(output));
            Assert.Equal(1, output.RefCnt());
            Assert.True(channel.FinishAndReleaseAll());
            Assert.Equal(0, input.RefCnt());
            Assert.Equal(0, output.RefCnt());
            Assert.Null(channel.ReadInbound());
            Assert.Null(channel.ReadOutbound());
        }
        finally
        {
            Release(input, output);
        }
    }

    [Fact]
    public void TestReleaseInbound()
    {
        var input = Unpooled.Buffer();
        var output = Unpooled.Buffer();

        try
        {
            var channel = new EmbeddedChannel();
            Assert.True(channel.WriteInbound(input));
            Assert.Equal(1, input.RefCnt());
            Assert.True(channel.WriteOutbound(output));
            Assert.Equal(1, output.RefCnt());
            Assert.True(channel.ReleaseInbound());
            Assert.Equal(0, input.RefCnt());
            Assert.Equal(1, output.RefCnt());
            Assert.True(channel.Finish());
            Assert.Null(channel.ReadInbound());
            var buffer = channel.ReadOutbound<ByteBuf>();
            Assert.Same(output, buffer);
            buffer.Release();
            Assert.Null(channel.ReadOutbound());
        }
        finally
        {
            Release(input, output);
        }
    }

    [Fact]
    public void TestReleaseOutbound()
    {
        var input = Unpooled.Buffer();
        var output = Unpooled.Buffer();

        try
        {
            var channel = new EmbeddedChannel();
            Assert.True(channel.WriteInbound(input));
            Assert.Equal(1, input.RefCnt());
            Assert.True(channel.WriteOutbound(output));
            Assert.Equal(1, output.RefCnt());
            Assert.True(channel.ReleaseOutbound());
            Assert.Equal(1, input.RefCnt());
            Assert.Equal(0, output.RefCnt());
            Assert.True(channel.Finish());
            Assert.Null(channel.ReadOutbound());
            var buffer = channel.ReadInbound<ByteBuf>();
            Assert.Same(input, buffer);
            buffer.Release();
            Assert.Null(channel.ReadInbound());
        }
        finally
        {
            Release(input, output);
        }
    }

    [Fact]
    public void TestWriteLater()
    {
        var channel = new EmbeddedChannel(new DeferredWriteHandler());
        var message = new object();
        Assert.True(channel.WriteOutbound(message));
        Assert.True(channel.Finish());
        Assert.Same(message, channel.ReadOutbound());
        Assert.Null(channel.ReadOutbound());
    }

    [Fact]
    public async Task TestWriteScheduled()
    {
        const int delay = 500;
        var channel = new EmbeddedChannel(new DeferredWriteHandler(delay));
        var message = new object();
        Assert.False(channel.WriteOutbound(message));
        await Task.Delay(delay * 2, TestContext.Current.CancellationToken);
        Assert.True(channel.Finish());
        Assert.Same(message, channel.ReadOutbound());
        Assert.Null(channel.ReadOutbound());
    }

    [Fact]
    public void TestFlushInbound()
    {
        using var latch = new CountdownEvent(1);
        var channel = new EmbeddedChannel(new InboundActions { ReadComplete = _ => latch.Signal() });
        channel.FlushInbound();
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #channelReadComplete() in time.");
    }

    [Fact]
    public async Task TestWriteOneInbound()
    {
        using var latch = new CountdownEvent(1);
        int flushCount = 0;
        var channel = new EmbeddedChannel(new InboundActions
        {
            ReadAction = (_, msg) =>
            {
                ReferenceCountUtil.Release(msg);
                latch.Signal();
            },
            ReadComplete = _ => Interlocked.Increment(ref flushCount)
        });
        await channel.WriteOneInboundAsync("Hello, Netty!");
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #channelRead() in time.");
        await channel.CloseAsync();
        // There was no #flushInbound() call so nobody should have called
        // #channelReadComplete()
        Assert.Equal(0, flushCount);
    }

    [Fact]
    public void TestFlushOutbound()
    {
        using var latch = new CountdownEvent(1);
        var channel = new EmbeddedChannel(new OutboundActions { FlushAction = _ => latch.Signal() });
        channel.FlushOutbound();
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #flush() in time.");
    }

    [Fact]
    public async Task TestWriteOneOutbound()
    {
        using var latch = new CountdownEvent(1);
        int flushCount = 0;
        var channel = new EmbeddedChannel(new OutboundActions
        {
            WriteAction = (ctx, msg, token) =>
            {
                Task task = ctx.WriteAsync(msg, token);
                latch.Signal();
                return task;
            },
            FlushAction = _ => Interlocked.Increment(ref flushCount)
        });
        // This shouldn't trigger a #flush()
        Task write = channel.WriteOneOutboundAsync("Hello, Netty!");
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #write() in time.");
        await channel.CloseAsync();
        // There was no #flushOutbound() call so nobody should have called #flush()
        Assert.Equal(0, flushCount);
        // Observe the native Task representing the unflushed write failed by close.
        await Assert.ThrowsAnyAsync<ClosedChannelException>(() => write);
    }

    [Fact]
    public async Task TestEnsureOpen()
    {
        var channel = new EmbeddedChannel();
        await channel.CloseAsync();
        Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteOutbound("Hello, Netty!"));
        ByteBuf inbound = Unpooled.Buffer(1).WriteByte(1);
        ByteBuf outbound = Unpooled.Buffer(1).WriteByte(1);
        Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteInbound(inbound));
        Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteOutbound(outbound));
        Assert.Equal(0, inbound.RefCnt());
        Assert.Equal(0, outbound.RefCnt());

        ByteBuf oneInbound = Unpooled.Buffer(1).WriteByte(1);
        ByteBuf oneOutbound = Unpooled.Buffer(1).WriteByte(1);
        await Assert.ThrowsAnyAsync<ClosedChannelException>(() => channel.WriteOneInboundAsync(oneInbound));
        await Assert.ThrowsAnyAsync<ClosedChannelException>(() => channel.WriteOneOutboundAsync(oneOutbound));
        Assert.Equal(0, oneInbound.RefCnt());
        Assert.Equal(0, oneOutbound.RefCnt());
    }

    [Fact]
    public async Task TestWriteInboundReleasesMessagesWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf first = RetainedBuffer();
        ByteBuf second = RetainedBuffer();
        try
        {
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteInbound(first, second));
            AssertReleasedOnce(first, second);
        }
        finally
        {
            ReleaseFully(first, second);
        }
    }

    [Fact]
    public async Task TestWriteOutboundReleasesMessagesWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf first = RetainedBuffer();
        ByteBuf second = RetainedBuffer();
        try
        {
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteOutbound(first, second));
            AssertReleasedOnce(first, second);
        }
        finally
        {
            ReleaseFully(first, second);
        }
    }

    [Fact]
    public async Task TestWriteOneInboundReleasesMessageWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf msg = RetainedBuffer();
        try
        {
            Task write = channel.WriteOneInboundAsync(msg);
            AssertReleasedOnce(msg);
            await Assert.ThrowsAnyAsync<ClosedChannelException>(() => write);
        }
        finally
        {
            ReleaseFully(msg);
        }
    }

    [Fact]
    public async Task TestWriteOneOutboundReleasesMessageWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf msg = RetainedBuffer();
        try
        {
            Task write = channel.WriteOneOutboundAsync(msg);
            AssertReleasedOnce(msg);
            await Assert.ThrowsAnyAsync<ClosedChannelException>(() => write);
        }
        finally
        {
            ReleaseFully(msg);
        }
    }

    [Fact]
    public async Task TestWriteInboundReleasesMixedBatchWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf buf = RetainedBuffer();
        IByteBufHolder holder = new DefaultByteBufHolder(RetainedBuffer());
        try
        {
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteInbound(buf, "not reference counted", holder));
            AssertReleasedOnce(buf, holder);
        }
        finally
        {
            ReleaseFully(buf, holder);
        }
    }

    [Fact]
    public async Task TestWriteOutboundReleasesMixedBatchWhenClosed()
    {
        EmbeddedChannel channel = await ClosedChannel();
        ByteBuf buf = RetainedBuffer();
        IByteBufHolder holder = new DefaultByteBufHolder(RetainedBuffer());
        try
        {
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteOutbound(buf, "not reference counted", holder));
            AssertReleasedOnce(buf, holder);
        }
        finally
        {
            ReleaseFully(buf, holder);
        }
    }

    [Fact]
    public async Task TestQueuedInboundMessageSurvivesFailedWriteAfterClose()
    {
        EmbeddedChannel channel = new EmbeddedChannel();
        ByteBuf queued = Unpooled.Buffer().WriteByte(1);
        ByteBuf rejected = Unpooled.Buffer().WriteByte(2);
        try
        {
            Assert.True(channel.WriteInbound(queued));
            await channel.CloseAsync();
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteInbound(rejected));

            Assert.Equal(1, queued.RefCnt());
            Assert.Same(queued, channel.ReadInbound());
        }
        finally
        {
            ReleaseFully(queued, rejected);
        }
    }

    [Fact]
    public async Task TestQueuedOutboundMessageSurvivesFailedWriteAfterClose()
    {
        EmbeddedChannel channel = new EmbeddedChannel();
        ByteBuf queued = Unpooled.Buffer().WriteByte(1);
        ByteBuf rejected = Unpooled.Buffer().WriteByte(2);
        try
        {
            Assert.True(channel.WriteOutbound(queued));
            await channel.CloseAsync();
            Assert.ThrowsAny<ClosedChannelException>(() => channel.WriteOutbound(rejected));

            Assert.Equal(1, queued.RefCnt());
            Assert.Same(queued, channel.ReadOutbound());
        }
        finally
        {
            ReleaseFully(queued, rejected);
        }
    }

    [Fact]
    public void TestCloseDuringWriteOutboundBatchReleasesEachMessageOnce()
    {
        bool closed = false;
        EmbeddedChannel channel = new EmbeddedChannel(new OutboundActions
        {
            WriteAction = (ctx, msg, token) =>
            {
                if (!closed)
                {
                    closed = true;
                    _ = ctx.Channel().CloseAsync(token);
                }

                return ctx.WriteAsync(msg, token);
            },
            FlushAction = ctx => ctx.Flush()
        });
        ByteBuf first = RetainedBuffer();
        ByteBuf second = RetainedBuffer();
        ByteBuf third = RetainedBuffer();
        try
        {
            Exception error = Record.Exception(() =>
            {
                channel.WriteOutbound(first, second, third);
            });
            Assert.False(error is IllegalReferenceCountException);
            AssertReleasedOnce(first, second, third);
        }
        finally
        {
            ReleaseFully(first, second, third);
        }
    }

    private static async Task<EmbeddedChannel> ClosedChannel()
    {
        EmbeddedChannel channel = new EmbeddedChannel();
        await channel.CloseAsync();
        return channel;
    }

    // One reference belongs to the channel and one to the test.
    private static ByteBuf RetainedBuffer()
    {
        return Unpooled.Buffer().WriteByte(1).Retain();
    }

    // The channel must release each message exactly once, leaving the test's reference.
    private static void AssertReleasedOnce(params IReferenceCounted[] msgs)
    {
        foreach (IReferenceCounted msg in msgs)
        {
            Assert.Equal(1, msg.RefCnt());
        }
    }

    private static void ReleaseFully(params IReferenceCounted[] msgs)
    {
        foreach (IReferenceCounted msg in msgs)
        {
            int count = msg.RefCnt();
            if (count > 0)
            {
                msg.Release(count);
            }
        }
    }

    [Fact]
    public async Task TestHandleInboundMessage()
    {
        using var latch = new CountdownEvent(1);
        var channel = new MessageHandlingChannel(true, latch);
        await channel.WriteOneInboundAsync("Hello, Netty!");
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #handleInboundMessage() in time.");
    }

    [Fact]
    public void TestHandleOutboundMessage()
    {
        using var latch = new CountdownEvent(1);
        var channel = new MessageHandlingChannel(false, latch);
        Task write = channel.WriteOneOutboundAsync("Hello, Netty!");
        Assert.False(latch.Wait(TimeSpan.FromMilliseconds(50)), "Somebody called unexpectedly #flush()");
        channel.FlushOutbound();
        Assert.True(latch.Wait(TimeSpan.FromSeconds(1)), "Nobody called #handleOutboundMessage() in time.");
        Assert.True(write.IsCompletedSuccessfully);
    }

    [Fact(Timeout = 5000)]
    public void TestChannelInactiveFired()
    {
        bool inactive = false;
        var channel = new EmbeddedChannel(new InboundActions
        {
            ExceptionAction = (ctx, cause) =>
            {
                _ = ctx.CloseAsync();
            },
            Inactive = _ => inactive = true
        });
        channel.Pipeline().FireExceptionCaught(new InvalidOperationException());
        Assert.True(inactive);
    }

    [Fact]
    public async Task TestReRegisterEventLoop()
    {
        using var unregistered = new CountdownEvent(1);
        using var registered = new CountdownEvent(2);
        var channel = new EmbeddedChannel(new InboundActions
        { Unregistered = _ => unregistered.Signal(), Registered = _ => registered.Signal() });
        var loop = new EmbeddedEventLoop();
        await channel.DeregisterAsync();
        await loop.RegisterAsync(channel);
        Assert.True(unregistered.Wait(TimeSpan.FromSeconds(5)), "Channel was not unregistered in time.");
        Assert.True(registered.Wait(TimeSpan.FromSeconds(5)), "Channel was not registered in time.");
        using var taskLatch = new CountdownEvent(1);
        channel.EventLoop().Execute(() => taskLatch.Signal());
        channel.RunPendingTasks();
        Assert.True(taskLatch.Wait(TimeSpan.FromSeconds(5)), "Task was not executed in time.");
    }

    [Fact]
    public void TestRunPendingTasksForNotRegisteredChannel()
    {
        var channel = new EmbeddedChannel(false, false);
        Assert.Equal(-1, channel.RunScheduledPendingTasks());
        channel.CheckException();

        channel.RunPendingTasks();
        channel.CheckException();
    }

    [Fact(Timeout = 30000)] // generous timeout, just make sure we don't actually wait for the full 10 mins...
    public void TestAdvanceTime()
    {
        var channel = new EmbeddedChannel();
        Task future10 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(10));
        Task future20 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(20));
        channel.RunPendingTasks();
        Assert.False(future10.IsCompleted);
        Assert.False(future20.IsCompleted);
        channel.AdvanceTimeBy(TimeSpan.FromMinutes(10));
        channel.RunPendingTasks();
        Assert.True(future10.IsCompleted);
        Assert.False(future20.IsCompleted);
    }

    [Fact(Timeout = 30000)] // generous timeout, just make sure we don't actually wait for the full 10 mins...
    public void TestFreezeTime()
    {
        var channel = new EmbeddedChannel();
        channel.FreezeTime();
        // this future will complete after 10min
        Task future10 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(10));
        // this future will complete after 10min + 1ns
        // Adaptation: one TimeSpan tick is the smallest native CLR scheduling interval (100 ns).
        Task future101 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(10) + TimeSpan.FromTicks(1));
        // this future will complete after 20min
        Task future20 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(20));
        channel.RunPendingTasks();
        Assert.False(future10.IsCompleted);
        Assert.False(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
        channel.AdvanceTimeBy(TimeSpan.FromMinutes(10));
        channel.RunPendingTasks();
        Assert.True(future10.IsCompleted);
        Assert.False(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
        Ticker ticker = channel.EventLoop().Ticker();
        long frozen = ticker.NanoTime();
        channel.UnfreezeTime();
        // The CLR deadline is one 100 ns tick past the frozen instant, not one nanosecond.
        Assert.True(SpinWait.SpinUntil(() => ticker.NanoTime() - frozen >= 100, TimeSpan.FromSeconds(1)));
        channel.RunPendingTasks();
        Assert.True(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
    }

    [Fact(Timeout = 30000)] // generous timeout, just make sure we don't actually wait for the full 10 mins...
    public void TestCustomTicker()
    {
        MockTicker ticker = Ticker.NewMockTicker();
        var channel = new EmbeddedChannel.Builder().Ticker(ticker).Build();
        // this future will complete after 10min
        Task future10 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(10));
        // this future will complete after 10min + 1ns
        // Adaptation: one TimeSpan tick retains the original strict next-deadline boundary.
        Task future101 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(10) + TimeSpan.FromTicks(1));
        // this future will complete after 20min
        Task future20 = channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromMinutes(20));
        channel.RunPendingTasks();
        Assert.False(future10.IsCompleted);
        Assert.False(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
        ticker.Advance(TimeSpan.FromMinutes(10));
        channel.RunPendingTasks();
        Assert.True(future10.IsCompleted);
        Assert.False(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
        ticker.Advance(TimeSpan.FromTicks(1));
        channel.RunPendingTasks();
        Assert.True(future101.IsCompleted);
        Assert.False(future20.IsCompleted);
    }

    [Fact]
    public void TestDefaultTickerCannotSleep()
    {
        var ticker = new EmbeddedChannel().EventLoop().Ticker();
        Assert.Throws<NotSupportedException>(() => ticker.Sleep(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void TestHasPendingTasks()
    {
        var channel = new EmbeddedChannel();
        channel.FreezeTime();
        // simple execute
        Assert.False(channel.HasPendingTasks());
        channel.EventLoop().Execute(() =>
        {
        });
        Assert.True(channel.HasPendingTasks());
        channel.RunPendingTasks();
        Assert.False(channel.HasPendingTasks());
        // schedule in the future (note: time is frozen above)
        channel.EventLoop().ScheduleAsync(() =>
        {
        }, TimeSpan.FromSeconds(1));
        Assert.False(channel.HasPendingTasks());
        channel.RunPendingTasks();
        Assert.False(channel.HasPendingTasks());
        channel.AdvanceTimeBy(TimeSpan.FromSeconds(1));
        Assert.True(channel.HasPendingTasks());
        channel.RunPendingTasks();
        Assert.False(channel.HasPendingTasks());
    }

    [Fact]
    public void TestReentrantClose()
    {
        var channel = new EmbeddedChannel(new ReentrantCloseHandler());
        channel.WriteInbound("foo");
        channel.CheckException();
    }

    private static void Release(params ByteBuf[] buffers)
    {
        foreach (var buffer in buffers)
        {
            if (buffer.RefCnt() > 0)
            {
                buffer.Release();
            }
        }
    }
    private sealed class InboundActions : ChannelInboundHandlerAdapter
    {
        internal Action<IChannelHandlerContext, object> ReadAction;
        internal Action<IChannelHandlerContext> ReadComplete, Inactive, Registered, Unregistered;
        internal Action<IChannelHandlerContext, Exception> ExceptionAction;
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReadAction(ctx, msg);
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            if (ReadComplete == null)
            {
                base.ChannelReadComplete(ctx);
            }
            else
            {
                ReadComplete(ctx);
            }
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            if (Inactive == null)
            {
                base.ChannelInactive(ctx);
            }
            else
            {
                Inactive(ctx);
            }
        }

        public override void ChannelRegistered(IChannelHandlerContext ctx)
        {
            if (Registered == null)
            {
                base.ChannelRegistered(ctx);
            }
            else
            {
                Registered(ctx);
            }
        }

        public override void ChannelUnregistered(IChannelHandlerContext ctx)
        {
            if (Unregistered == null)
            {
                base.ChannelUnregistered(ctx);
            }
            else
            {
                Unregistered(ctx);
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (ExceptionAction == null)
            {
                base.ExceptionCaught(ctx, cause);
            }
            else
            {
                ExceptionAction(ctx, cause);
            }
        }
    }
    private sealed class AddedHandler(Action<IChannelHandlerContext> callback) : ChannelHandlerAdapter
    {
        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            callback(ctx);
        }
    }
    private sealed class OutboundActions : ChannelOutboundHandlerAdapter
    {
        internal Func<IChannelHandlerContext, object, CancellationToken, Task> WriteAction;
        internal Action<IChannelHandlerContext> FlushAction;
        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken token)
        {
            return WriteAction(ctx, msg, token);
        }

        public override void Flush(IChannelHandlerContext ctx)
        {
            FlushAction(ctx);
        }
    }
    private sealed class DeferredWriteHandler(int delayMillis = 0) : ChannelOutboundHandlerAdapter
    {
        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken token)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task WriteLater()
            {
                try
                {
                    if (delayMillis == 0)
                    {
                        await ctx.WriteAsync(msg, token);
                    }
                    else
                    {
                        await ctx.WriteAndFlushAsync(msg, token);
                    }

                    completion.TrySetResult();
                }
                catch (Exception error)
                {
                    completion.TrySetException(error);
                }
            }

            if (delayMillis == 0)
            {
                ctx.Executor().Execute(() => _ = WriteLater());
            }
            else
            {
                ctx.Executor().ScheduleAsync(() => _ = WriteLater(), TimeSpan.FromMilliseconds(delayMillis));
            }

            return completion.Task;
        }
    }
    private sealed class EventOutboundHandler : ChannelOutboundHandlerAdapter
    {
        internal const int DISCONNECT = 0, CLOSE = 1;
        private readonly Queue<int> _queue = new();
        public override Task DisconnectAsync(IChannelHandlerContext ctx, CancellationToken token)
        {
            _queue.Enqueue(DISCONNECT);
            return Task.CompletedTask;
        }

        public override Task CloseAsync(IChannelHandlerContext ctx, CancellationToken token)
        {
            _queue.Enqueue(CLOSE);
            return Task.CompletedTask;
        }

        internal int? PollEvent()
        {
            return _queue.TryDequeue(out var result) ? result : null;
        }
    }
    private sealed class FailingCloseHandler : ChannelOutboundHandlerAdapter
    {
        public override Task CloseAsync(IChannelHandlerContext ctx, CancellationToken token)
        {
            return Task.FromException(new Exception());
        }
    }
    private sealed class MessageHandlingChannel(bool inbound, CountdownEvent latch) : EmbeddedChannel
    {
        protected override void HandleInboundMessage(object msg)
        {
            if (inbound)
            {
                latch.Signal();
            }
            else
            {
                base.HandleInboundMessage(msg);
            }
        }

        protected override void HandleOutboundMessage(object msg)
        {
            if (!inbound)
            {
                latch.Signal();
            }
            else
            {
                base.HandleOutboundMessage(msg);
            }
        }
    }
    private sealed class ReentrantCloseHandler : ChannelInboundHandlerAdapter
    {
        private bool _runningRead;
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            _runningRead = true;

            try
            {
                _ = ctx.Channel().CloseAsync();
            }
            finally
            {
                _runningRead = false;
            }
        }

        public override void HandlerRemoved(IChannelHandlerContext ctx)
        {
            if (_runningRead)
            {
                throw new InvalidOperationException("Reentrant handlerRemoved");
            }
        }
    }
}
#pragma warning restore xUnit1051, xUnit1069
