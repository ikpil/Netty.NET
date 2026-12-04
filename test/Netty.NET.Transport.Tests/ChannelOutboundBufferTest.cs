/*
 * Copyright 2012 The Netty Project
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
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Collections;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051, xUnit1069 // Original default-token calls are bounded by fixture timeouts/latches.
public class ChannelOutboundBufferTest
{
    [Fact]
    public void TestEmptyNioBuffers()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        Assert.Equal(0, buffer.NioBufferCount());
        var buffers = buffer.NioBuffers();
        Assert.NotNull(buffers);

        foreach (var b in buffers)
        {
            Assert.True(b.IsEmpty);
        }

        Assert.Equal(0, buffer.NioBufferCount());
        Release(buffer);
    }

    [Fact]
    public void TestNioBuffersCancelledRemoveBytes()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        var b1 = Unpooled.WrappedBuffer(new byte[] { 0 });
        int r1 = b1.ReadableBytes();
        Task p1 = buffer.AddMessage(b1, r1);
        var b2 = Unpooled.WrappedBuffer(new byte[] { 0, 1 });
        int r2 = b2.ReadableBytes();
        using var cancellation = new CancellationTokenSource();
        Task p2 = buffer.AddMessage(b2, r2, cancellation.Token);
        cancellation.Cancel();
        var b3 = Unpooled.WrappedBuffer(new byte[] { 0 });
        int r3 = b3.ReadableBytes();
        Task p3 = buffer.AddMessage(b3, r3);
        buffer.AddFlush();
        var buffers = buffer.NioBuffers();
        Assert.Equal(2, buffer.NioBufferCount());
        Assert.NotNull(buffers);
        Assert.Equal(r1, buffers[0].Length);
        Assert.Equal(r3, buffers[1].Length);
        buffer.RemoveBytes(r1 + r3);
        Assert.Equal(0, b1.RefCnt());
        Assert.Equal(0, b2.RefCnt());
        Assert.Equal(0, b3.RefCnt());
        Assert.True(buffer.IsEmpty());
        Assert.True(p1.IsCompletedSuccessfully);
        Assert.True(p2.IsCanceled);
        Assert.True(p3.IsCompletedSuccessfully);
        Release(buffer);
    }

    [Fact]
    public void TestNioBuffersSingleBacked()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        Assert.Equal(0, buffer.NioBufferCount());
        var buf = Unpooled.CopiedBuffer("buf1", Encoding.ASCII);
        var nioBuf = buf.ReadableMemory;
        buffer.AddMessage(buf, buf.ReadableBytes());
        Assert.Equal(0, buffer.NioBufferCount());
        buffer.AddFlush();
        var buffers = buffer.NioBuffers();
        Assert.NotNull(buffers);
        Assert.Equal(1, buffer.NioBufferCount());

        for (int i = 0; i < buffer.NioBufferCount(); i++)
        {
            if (i == 0)
            {
                Assert.True(buffers[i].Span.SequenceEqual(nioBuf.Span));
            }
            else
            {
                Assert.True(buffers[i].IsEmpty);
            }
        }

        Release(buffer);
    }

    [Fact]
    public void TestNioBuffersExpand()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        var buf = Unpooled.DirectBuffer().WriteBytes(Encoding.ASCII.GetBytes("buf1"));

        for (int i = 0; i < 64; i++)
        {
            buffer.AddMessage(buf.Copy(), buf.ReadableBytes());
        }

        Assert.Equal(0, buffer.NioBufferCount());
        buffer.AddFlush();
        var buffers = buffer.NioBuffers();
        Assert.Equal(64, buffer.NioBufferCount());

        for (int i = 0; i < buffer.NioBufferCount(); i++)
        {
            Assert.True(buffers[i].Span.SequenceEqual(buf.ReadableMemory.Span));
        }

        Release(buffer);
        buf.Release();
    }

    [Fact]
    public void TestNioBuffersExpand2()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        var comp = Unpooled.CompositeBuffer(256);
        var buf = Unpooled.DirectBuffer().WriteBytes(Encoding.ASCII.GetBytes("buf1"));

        for (int i = 0; i < 65; i++)
        {
            comp.AddComponent(buf.Copy(), true);
        }

        buffer.AddMessage(comp, comp.ReadableBytes());
        Assert.Equal(0, buffer.NioBufferCount());
        buffer.AddFlush();
        var buffers = buffer.NioBuffers();
        Assert.Equal(65, buffer.NioBufferCount());

        for (int i = 0; i < buffer.NioBufferCount(); i++)
        {
            if (i < 65)
            {
                Assert.True(buffers[i].Span.SequenceEqual(buf.ReadableMemory.Span));
            }
            else
            {
                Assert.True(buffers[i].IsEmpty);
            }
        }

        Release(buffer);
        buf.Release();
    }

    [Fact]
    public void TestNioBuffersMaxCount()
    {
        var channel = new TestChannel();
        var buffer = new ChannelOutboundBuffer(channel);
        var comp = Unpooled.CompositeBuffer(256);
        var buf = Unpooled.DirectBuffer().WriteBytes(Encoding.ASCII.GetBytes("buf1"));

        for (int i = 0; i < 65; i++)
        {
            comp.AddComponent(buf.Copy(), true);
        }

        int segments = 0;

        foreach (var _ in comp.ReadableSequence)
        {
            segments++;
        }

        Assert.Equal(65, segments);
        buffer.AddMessage(comp, comp.ReadableBytes());
        Assert.Equal(0, buffer.NioBufferCount());
        buffer.AddFlush();
        const int maxCount = 10; // less than comp.nioBufferCount()
        var buffers = buffer.NioBuffers(maxCount, int.MaxValue);
        Assert.True(buffer.NioBufferCount() <= maxCount, "Should not be greater than maxCount");

        for (int i = 0; i < buffer.NioBufferCount(); i++)
        {
            Assert.True(buffers[i].Span.SequenceEqual(buf.ReadableMemory.Span));
        }

        Release(buffer);
        buf.Release();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestNioBuffersPreserveMixedSegmentsAcrossGatheringLimit(bool pooled)
    {
        const int maxCount = 1024;
        const int segmentCount = maxCount + 1;
        var native = new NativeMemoryAllocator();
        using var pooledAllocator = pooled ? new PooledByteBufAllocator(false, maxOrder: 1, nativeAllocator: native) : null;
        IByteBufAllocator allocator = pooled ? pooledAllocator : new UnpooledByteBufAllocator(false, native);
        var buffer = new ChannelOutboundBuffer(new TestChannel());
        var composite = allocator.CompositeBuffer(segmentCount);
        var expected = new ReadOnlyMemory<byte>[segmentCount];

        try
        {
            for (int i = 0; i < segmentCount; i++)
            {
                ByteBuf component = i % 2 == 0
                    ? allocator.DirectBuffer(1, 1).WriteByte(i % 251).AsReadOnly()
                    : allocator.HeapBuffer(1, 1).WriteByte(i % 251);
                composite.AddComponent(component, true);
                expected[i] = component.ReadableMemory;
            }

            Task write = buffer.AddMessage(composite, segmentCount);
            buffer.AddFlush();

            ReadOnlyMemory<byte>[] first = buffer.NioBuffers(maxCount, int.MaxValue);
            Assert.Equal(maxCount, buffer.NioBufferCount());
            for (int i = 0; i < maxCount; i++)
            {
                Assert.True(expected[i].Equals(first[i]));
            }

            buffer.RemoveBytes(maxCount);
            Assert.False(write.IsCompleted);

            ReadOnlyMemory<byte>[] last = buffer.NioBuffers(maxCount, int.MaxValue);
            Assert.Equal(1, buffer.NioBufferCount());
            Assert.True(expected[maxCount].Equals(last[0]));

            buffer.RemoveBytes(1);
            Assert.True(write.IsCompletedSuccessfully);
            Assert.True(buffer.IsEmpty());
            Assert.Equal(0, composite.RefCnt());
        }
        finally
        {
            Release(buffer);
            if (composite.RefCnt() != 0)
            {
                composite.Release();
            }
        }
    }

    [Fact]
    public void TestWritability()
    {
        var text = new StringBuilder();
        var channel = NewRecordingChannel(text);
        channel.Config().SetWriteBufferLowWaterMark(128 + ChannelOutboundBuffer.CHANNEL_OUTBOUND_BUFFER_ENTRY_OVERHEAD);
        channel.Config().SetWriteBufferHighWaterMark(256 + ChannelOutboundBuffer.CHANNEL_OUTBOUND_BUFFER_ENTRY_OVERHEAD);
        _ = channel.WriteAsync(Unpooled.Buffer().WriteZero(128));
        // Ensure exceeding the low watermark does not make channel unwritable.
        _ = channel.WriteAsync(Unpooled.Buffer().WriteZero(2));
        Assert.Equal("", text.ToString());
        channel.OutboundBuffer().AddFlush();
        // Ensure exceeding the high watermark makes channel unwritable.
        _ = channel.WriteAsync(Unpooled.Buffer().WriteZero(127));
        Assert.Equal("false ", text.ToString());
        // Ensure going down to the low watermark makes channel writable again by flushing the first write.
        Assert.True(channel.OutboundBuffer().Remove());
        Assert.True(channel.OutboundBuffer().Remove());
        Assert.Equal(127L + ChannelOutboundBuffer.CHANNEL_OUTBOUND_BUFFER_ENTRY_OVERHEAD, channel.OutboundBuffer().TotalPendingWriteBytes());
        Assert.Equal("false true ", text.ToString());
        SafeClose(channel);
    }

    [Fact]
    public void TestUserDefinedWritability()
    {
        var text = new StringBuilder();
        var channel = NewRecordingChannel(text);
        channel.Config().SetWriteBufferLowWaterMark(128);
        channel.Config().SetWriteBufferHighWaterMark(256);
        var buffer = channel.OutboundBuffer();

        // Ensure that the default value of a user-defined writability flag is true.
        for (int i = 1; i <= 30; i++)
        {
            Assert.True(buffer.GetUserDefinedWritability(i));
        }

        // Ensure that setting a user-defined writability flag to false affects channel.isWritable();
        buffer.SetUserDefinedWritability(1, false);
        channel.RunPendingTasks();
        Assert.Equal("false ", text.ToString());
        // Ensure that setting a user-defined writability flag to true affects channel.isWritable();
        buffer.SetUserDefinedWritability(1, true);
        channel.RunPendingTasks();
        Assert.Equal("false true ", text.ToString());
        SafeClose(channel);
    }

    [Fact]
    public void TestUserDefinedWritability2()
    {
        var text = new StringBuilder();
        var channel = NewRecordingChannel(text);
        channel.Config().SetWriteBufferLowWaterMark(128);
        channel.Config().SetWriteBufferHighWaterMark(256);
        var buffer = channel.OutboundBuffer();
        // Ensure that setting a user-defined writability flag to false affects channel.isWritable()
        buffer.SetUserDefinedWritability(1, false);
        channel.RunPendingTasks();
        Assert.Equal("false ", text.ToString());
        // Ensure that setting another user-defined writability flag to false does not trigger
        // channelWritabilityChanged.
        buffer.SetUserDefinedWritability(2, false);
        channel.RunPendingTasks();
        Assert.Equal("false ", text.ToString());
        // Ensure that setting only one user-defined writability flag to true does not affect channel.isWritable()
        buffer.SetUserDefinedWritability(1, true);
        channel.RunPendingTasks();
        Assert.Equal("false ", text.ToString());
        // Ensure that setting all user-defined writability flags to true affects channel.isWritable()
        buffer.SetUserDefinedWritability(2, true);
        channel.RunPendingTasks();
        Assert.Equal("false true ", text.ToString());
        SafeClose(channel);
    }

    [Fact]
    public void TestMixedWritability()
    {
        var text = new StringBuilder();
        var channel = NewRecordingChannel(text);
        channel.Config().SetWriteBufferLowWaterMark(128);
        channel.Config().SetWriteBufferHighWaterMark(256);
        var buffer = channel.OutboundBuffer();
        // Trigger channelWritabilityChanged() by writing a lot.
        _ = channel.WriteAsync(Unpooled.Buffer().WriteZero(257));
        Assert.Equal("false ", text.ToString());
        // Ensure that setting a user-defined writability flag to false does not trigger channelWritabilityChanged()
        buffer.SetUserDefinedWritability(1, false);
        channel.RunPendingTasks();
        Assert.Equal("false ", text.ToString());
        // Ensure reducing the totalPendingWriteBytes down to zero does not trigger channelWritabilityChanged()
        // because of the user-defined writability flag.
        channel.Flush();
        Assert.Equal(0, buffer.TotalPendingWriteBytes());
        Assert.Equal("false ", text.ToString());
        // Ensure that setting the user-defined writability flag to true triggers channelWritabilityChanged()
        buffer.SetUserDefinedWritability(1, true);
        channel.RunPendingTasks();
        Assert.Equal("false true ", text.ToString());
        SafeClose(channel);
    }

    [Fact]
    public void TestWriteAndFlushFromWritabilityChangedCausedByCancelledWrite()
    {
        var writes = new List<Task>();
        var channel = new EmbeddedChannel(new WritabilityHandler(ctx =>
        {
            if (ctx.Channel().IsWritable() && writes.Count == 0)
            {
                writes.Add(ctx.WriteAndFlushAsync(Unpooled.WrappedBuffer(new byte[] { 2 })));
            }

            ctx.FireChannelWritabilityChanged(); }));
        channel.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(256, 512));
        var cancelledBuffer = Unpooled.Buffer().WriteZero(512);
        using var cancellation = new CancellationTokenSource();
        Task cancelled = channel.WriteAsync(cancelledBuffer, cancellation.Token);
        Task second = channel.WriteAsync(Unpooled.WrappedBuffer(new byte[] { 1 }));
        Assert.False(channel.IsWritable());
        cancellation.Cancel();
        Assert.True(cancelled.IsCanceled);
        // Releasing the cancelled write makes the channel writable while addFlush() runs.
        channel.Flush();
        Assert.True(channel.IsWritable());
        Assert.Single(writes);
        Assert.Equal(0, cancelledBuffer.RefCnt());
        Assert.True(second.IsCompletedSuccessfully);
        Assert.True(writes[0].IsCompletedSuccessfully);
        var buffer = channel.OutboundBuffer();
        Assert.True(buffer.IsEmpty());
        Assert.Equal(0, buffer.Size());
        Assert.Equal(0, buffer.TotalPendingWriteBytes());
        // The cancelled write is replaced by an empty buffer.
        AssertOutbound(channel, 0);
        AssertOutbound(channel, 1);
        AssertOutbound(channel, 2);
        Assert.Null(channel.ReadOutbound());
        Assert.False(channel.Finish());
        Assert.False(channel.IsOpen());
    }

    [Fact]
    public async Task TestCloseFromWritabilityChangedCausedByCancelledWrite()
    {
        int inactive = 0;
        var channel = new EmbeddedChannel(new WritabilityHandler(ctx =>
        {
            if (ctx.Channel().IsWritable())
            {
                _ = ctx.CloseAsync();
            }

            ctx.FireChannelWritabilityChanged(); }, () => Interlocked.Increment(ref inactive)));
        channel.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(256, 512));
        var cancelledBuffer = Unpooled.Buffer().WriteZero(512);
        using var cancellation = new CancellationTokenSource();
        Task cancelled = channel.WriteAsync(cancelledBuffer, cancellation.Token);
        var second = Unpooled.WrappedBuffer(new byte[] { 1 });
        Task secondFuture = channel.WriteAsync(second);
        var third = Unpooled.WrappedBuffer(new byte[] { 2 });
        Task thirdFuture = channel.WriteAsync(third);
        Assert.False(channel.IsWritable());
        cancellation.Cancel();
        Assert.True(cancelled.IsCanceled);
        // Releasing the cancelled write makes the channel writable while addFlush() runs.
        channel.Flush();
        channel.RunPendingTasks();
        Assert.False(channel.IsOpen());
        Assert.Equal(1, inactive);
        Assert.Equal(0, cancelledBuffer.RefCnt());
        await Assert.ThrowsAnyAsync<ClosedChannelException>(() => secondFuture);
        await Assert.ThrowsAnyAsync<ClosedChannelException>(() => thirdFuture);
        Assert.Equal(0, second.RefCnt());
        Assert.Equal(0, third.RefCnt());
        Assert.Null(channel.ReadOutbound());
        Assert.False(channel.Finish());
    }

    [Fact]
    public void TestMultipleCancelledWritesWithEarlierFlush()
    {
        int writable = 0, sizeAtEvent = -1;
        long pendingAtEvent = -1;
        object currentAtEvent = null;
        var channel = new EmbeddedChannel();
        var buffer = channel.OutboundBuffer();
        channel.Pipeline().AddLast(new WritabilityHandler(ctx =>
        {
            if (ctx.Channel().IsWritable())
            {
                writable++;
                sizeAtEvent = buffer.Size();
                pendingAtEvent = buffer.TotalPendingWriteBytes();
                currentAtEvent = buffer.Current();
            }

            ctx.FireChannelWritabilityChanged();
        }));
        channel.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(400, 800));
        // Use the ChannelOutboundBuffer directly so nothing is written and flushedEntry stays set after the flush.
        var live0 = Unpooled.WrappedBuffer(new byte[] { 0 });
        buffer.AddMessage(live0, 1);
        buffer.AddFlush();
        Assert.Equal(1, buffer.Size());
        Assert.Same(live0, buffer.Current());
        // Cancelled writes at the head, in the middle and at the tail of the second batch.
        var cancelledBuffers = new ByteBuf[3];
        var liveBuffers = new ByteBuf[2];
        var cancellations = new CancellationTokenSource[3];

        for (int i = 0; i < 3; i++)
        {
            cancelledBuffers[i] = Unpooled.Buffer().WriteZero(300);
            cancellations[i] = new CancellationTokenSource();
            buffer.AddMessage(cancelledBuffers[i], 300, cancellations[i].Token);

            if (i < 2)
            {
                liveBuffers[i] = Unpooled.WrappedBuffer(new byte[] { (byte)(i + 1) });
                buffer.AddMessage(liveBuffers[i], 1);
            }
        }

        Assert.False(channel.IsWritable());

        foreach (var cancellation in cancellations)
        {
            cancellation.Cancel();
        }

        buffer.AddFlush();
        Assert.Equal(1, writable);
        // The buffer must already be consistent when the event is fired.
        Assert.Equal(6, sizeAtEvent);
        Assert.Equal(buffer.TotalPendingWriteBytes(), pendingAtEvent);
        Assert.Same(live0, currentAtEvent);
        Assert.Equal(6, buffer.Size());
        Assert.True(channel.IsWritable());

        foreach (var data in cancelledBuffers)
        {
            Assert.Equal(0, data.RefCnt());
        }

        Assert.Equal(1, live0.RefCnt());

        foreach (var data in liveBuffers)
        {
            Assert.Equal(1, data.RefCnt());
        }

        Assert.True(channel.CloseAsync().IsCompletedSuccessfully);
        Assert.Equal(0, live0.RefCnt());

        foreach (var data in liveBuffers)
        {
            Assert.Equal(0, data.RefCnt());
        }

        Assert.Equal(0, buffer.TotalPendingWriteBytes());

        foreach (var cancellation in cancellations)
        {
            cancellation.Dispose();
        }
    }

    [Fact]
    public void TestWriteAndFlushFromReleaseOfCancelledWrite()
    {
        var channel = new EmbeddedChannel();
        var writes = new List<Task>();
        var message = new ReentrantMessage(() =>
        {
            // Release of a cancelled write runs user code which writes and flushes on the same channel.
            writes.Add(channel.WriteAndFlushAsync(Unpooled.WrappedBuffer(new byte[] { 2 })));
        });
        using var cancellation = new CancellationTokenSource();
        Task cancelled = channel.WriteAsync(message, cancellation.Token);
        Task second = channel.WriteAsync(Unpooled.WrappedBuffer(new byte[] { 1 }));
        cancellation.Cancel();
        Assert.True(cancelled.IsCanceled);
        channel.Flush();
        Assert.Single(writes);
        Assert.Equal(0, message.RefCnt());
        Assert.True(second.IsCompletedSuccessfully);
        Assert.True(writes[0].IsCompletedSuccessfully);
        var buffer = channel.OutboundBuffer();
        Assert.True(buffer.IsEmpty());
        Assert.Equal(0, buffer.Size());
        Assert.Equal(0, buffer.TotalPendingWriteBytes());
        // The cancelled write is replaced by an empty buffer.
        AssertOutbound(channel, 0);
        AssertOutbound(channel, 1);
        AssertOutbound(channel, 2);
        Assert.Null(channel.ReadOutbound());
        Assert.False(channel.Finish());
        Assert.False(channel.IsOpen());
    }

    [Fact(Timeout = 5000)]
    public async Task TestWriteTaskRejected()
    {
        var executor = new OneSlotExecutor();
        using var added = new CountdownEvent(1);
        using var removed = new CountdownEvent(1);
        var channel = new EmbeddedChannel();
        channel.Pipeline().AddLast(executor, "handler", new RejectWriteHandler(added, removed));
        // Lets wait until we are sure the handler was added.
        Assert.True(added.Wait(TimeSpan.FromSeconds(5)));
        using var execute = new ManualResetEventSlim();
        using var running = new ManualResetEventSlim();

        try
        {
            executor.Execute(() =>
            {
                running.Set();
                execute.Wait();
            });
            Assert.True(running.Wait(TimeSpan.FromSeconds(5)));
            executor.Execute(() =>
            {
            }); // Will not be executed but ensure the pending count is 1.
            Assert.Equal(1, executor.PendingTasks());
            Assert.Equal(0, channel.OutboundBuffer().TotalPendingWriteBytes());
            var data = Unpooled.Buffer(128).WriteZero(128);
            Task future = channel.WriteAsync(data);
            channel.RunPendingTasks();
            await Assert.ThrowsAsync<RejectedExecutionException>(() => future);
            Assert.Equal(0, data.RefCnt());
            // In case of rejected task we should not have anything pending.
            Assert.Equal(0, channel.OutboundBuffer().TotalPendingWriteBytes());
            execute.Set();

            while (executor.PendingTasks() != 0)
            {
                // Wait until there is no more pending task left.
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            channel.Pipeline().Remove("handler");
            // Ensure we do not try to shutdown the executor before we handled everything for the Channel. Otherwise
            // the Executor may reject when the Channel tries to add a task to it.
            Assert.True(removed.Wait(TimeSpan.FromSeconds(5)));
            SafeClose(channel);
        }
        finally
        {
            execute.Set();
            await executor.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }
    }

    private static EmbeddedChannel NewRecordingChannel(StringBuilder text)
    {
        return new(new WritabilityHandler(ctx =>
        {
            text.Append(ctx.Channel().IsWritable() ? "true" : "false").Append(' ');
        }));
    }

    private static void Release(ChannelOutboundBuffer buffer)
    {
        while (buffer.Remove())
        {
        }
    }

    private static void SafeClose(EmbeddedChannel channel)
    {
        channel.Finish();

        while (channel.ReadOutbound<ByteBuf>() is { } message)
        {
            message.Release();
        }
    }

    private static void AssertOutbound(EmbeddedChannel channel, int expected)
    {
        var buffer = channel.ReadOutbound<ByteBuf>();
        Assert.NotNull(buffer);

        try
        {
            if (expected == 0)
            {
                Assert.Equal(0, buffer.ReadableBytes());
            }
            else
            {
                Assert.Equal(1, buffer.ReadableBytes());
                Assert.Equal(expected, buffer.ReadByte());
            }
        }
        finally
        {
            buffer.Release();
        }
    }
    private sealed class WritabilityHandler(Action<IChannelHandlerContext> callback, Action inactive = null) : ChannelInboundHandlerAdapter
    {
        public override void ChannelWritabilityChanged(IChannelHandlerContext ctx)
        {
            callback(ctx);
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            inactive?.Invoke();
            ctx.FireChannelInactive();
        }
    }
    private sealed class ReentrantMessage(Action deallocate) : AbstractReferenceCounted
    {
        protected override void Deallocate()
        {
            deallocate();
        }

        public override IReferenceCounted Touch(object hint)
        {
            return this;
        }
    }
    private sealed class RejectWriteHandler(CountdownEvent handlerAddedLatch, CountdownEvent handlerRemovedLatch) : ChannelOutboundHandlerAdapter
    {
        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken token)
        {
            return Task.FromException(new InvalidOperationException("Should not be called"));
        }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            handlerAddedLatch.Signal();
        }

        public override void HandlerRemoved(IChannelHandlerContext ctx)
        {
            handlerRemovedLatch.Signal();
        }
    }
    private sealed class OneSlotExecutor() : SingleThreadEventExecutor(null, new DefaultThreadFactory("executorPool"), true, 1, RejectedExecutionHandlers.Reject())
    {
        protected override IQueue<Action> NewTaskQueue(int maxPendingTasks)
        {
            return base.NewTaskQueue(1);
        }

        protected override void Run()
        {
            do
            {
                var task = TakeTask();
                if (task != null)
                {
                    task();
                    UpdateLastExecutionTime();
                }
            } while (!ConfirmShutdown());
        }
    }
    private sealed class TestChannel : AbstractChannel
    {
        internal TestChannel() : base(null, new ChannelMetadata(false))
        {
            SetActive(true);
        }

        protected override EndPoint LocalAddress0()
        {
            throw new NotSupportedException();
        }

        protected override EndPoint RemoteAddress0()
        {
            throw new NotSupportedException();
        }

        protected override bool IsCompatible(IEventLoop loop)
        {
            return false;
        }

        protected override Task DoBindAsync(EndPoint address, CancellationToken token)
        {
            throw new NotSupportedException();
        }

        protected override Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken token)
        {
            throw new NotSupportedException();
        }

        protected override void DoClose()
        {
            throw new NotSupportedException();
        }

        protected override void DoBeginRead()
        {
            throw new NotSupportedException();
        }

        protected override Task DoWrite(object msg)
        {
            throw new NotSupportedException();
        }
    }
}
#pragma warning restore xUnit1051, xUnit1069
