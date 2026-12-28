/*
 * Copyright 2025 The Netty Project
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
using System.Threading.Channels;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringBufferRingTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsRegisterBufferRingSupported(), "Buffer ring registration is unavailable.");
    }

    [Fact]
    public void TestRegister()
    {
        LoadJNI();

        // Using cqeSize on purpose NOT a power of 2.
        using var ringBuffer = Native.CreateRingBuffer(8, 15, 0);
        var ringFd = ringBuffer.Fd;
        nint ioUringBufRingAddr = Native.IoUringRegisterBufRing(ringFd, 4, 1, 0);
        Assert.True(ioUringBufRingAddr > 0, $"Expected a positive buffer ring address, got {ioUringBufRingAddr}.");

        int freeRes = Native.IoUringUnRegisterBufRing(ringFd, ioUringBufRingAddr, 4, 1);
        Assert.Equal(0, freeRes);

        // Let io_uring determine the actual capacity.
        Assert.Equal(16, ringBuffer.IoUringCompletionQueue().RingCapacity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestProviderBufferRead(bool incremental)
    {
        LoadJNI();
        if (incremental)
        {
            Assert.SkipUnless(IoUring.IsRegisterBufferRingIncSupported(), "Incremental buffer rings unavailable.");
        }

        var token = TestContext.Current.CancellationToken;
        var buffers = Channel.CreateUnbounded<ByteBuf>();
        var events = Channel.CreateBounded<IoUringBufferRingExhaustedEvent>(1);
        var first = IoUringBufferRingConfig.NewBuilder().BufferGroupId(1).BufferRingSize(2)
                .BatchSize(2).Incremental(incremental).Allocator(new IoUringFixedBufferRingAllocator(1024))
                .BatchAllocation(false).Build();
        var second = IoUringBufferRingConfig.NewBuilder().BufferGroupId(2).BufferRingSize(16)
                .BatchSize(8).Incremental(incremental).Allocator(new IoUringFixedBufferRingAllocator(1024))
                .BatchAllocation(true).Build();
        var config = new IoUringIoHandlerConfig().SetBufferRingConfig(first, second);
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory(config));
        string randomString = Guid.NewGuid().ToString();

        try
        {
            IChannel server = await new ServerBootstrap().Channel<IoUringServerSocketChannel>().Group(group)
                    .ChildHandler(new BufferHandler(buffers.Writer, events.Writer))
                    .ChildOption(IoUringChannelOption.IO_URING_BUFFER_GROUP_ID, first.BufferGroupId())
                    .BindAsync(NetUtil.LOCALHOST, 0, token);
            Task<IChannel> connected = new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(server.LocalAddress(), token);
            IChannel client = await connected;
            Assert.True(connected.IsCompletedSuccessfully);

            ByteBuf writeBuffer = Unpooled.DirectBuffer(randomString.Length);
            ByteBufUtil.WriteAscii(writeBuffer, randomString);
            try
            {
                ByteBuf firstElement = await SendAndRecvMessage(client, writeBuffer, buffers.Reader, token);
                ByteBuf secondElement = null;
                try
                {
                    secondElement = await SendAndRecvMessage(client, writeBuffer, buffers.Reader, token);
                    (await SendAndRecvMessage(client, writeBuffer, buffers.Reader, token)).Release();
                }
                finally
                {
                    firstElement.Release();
                    secondElement?.Release();
                }

                (await SendAndRecvMessage(client, writeBuffer, buffers.Reader, token)).Release();
                (await SendAndRecvMessage(client, writeBuffer, buffers.Reader, token)).Release();
            }
            finally
            {
                writeBuffer.Release();
            }

            await server.CloseAsync(token);
            await client.CloseAsync(token);
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestProviderBufferReadWithRecvsendBundle(bool incremental)
    {
        LoadJNI();
        Assert.SkipUnless(IoUring.IsRecvsendBundleEnabled(), "RECVSEND_BUNDLE is disabled or unavailable.");
        Assert.SkipUnless(IoUring.IsRecvMultishotEnabled(), "Multishot receive unavailable.");
        if (incremental)
        {
            Assert.SkipUnless(IoUring.IsRegisterBufferRingIncSupported(), "Incremental buffer rings unavailable.");
        }

        const int chunkSize = 8;
        var token = TestContext.Current.CancellationToken;
        var ring = IoUringBufferRingConfig.NewBuilder().BufferGroupId(1).BufferRingSize(16)
                .BatchSize(8).Incremental(incremental).Allocator(new IoUringFixedBufferRingAllocator(chunkSize))
                .BatchAllocation(false).Build();
        var config = new IoUringIoHandlerConfig().SetBufferRingConfig(ring);
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory(config));
        var buffers = Channel.CreateUnbounded<ByteBuf>();
        Task shutdown = null;
        try
        {
            IChannel server = await new ServerBootstrap().Channel<IoUringServerSocketChannel>().Group(group)
                    .ChildHandler(new BufferHandler(buffers.Writer, null))
                    .ChildOption(IoUringChannelOption.IO_URING_BUFFER_GROUP_ID, (short)1).BindAsync(0, token);
            Task<IChannel> connected = new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(server.LocalAddress(), token);
            IChannel client = await connected;
            Assert.True(connected.IsCompletedSuccessfully);

            ByteBuf writeBuffer = Unpooled.DirectBuffer(chunkSize * 16);
            CompositeByteBuf received = Unpooled.CompositeBuffer();
            try
            {
                for (int i = 0; i < writeBuffer.Capacity(); i++)
                {
                    writeBuffer.WriteByte(i);
                }

                await client.WriteAndFlushAsync(writeBuffer.RetainedDuplicate(), token);
                do
                {
                    received.AddComponent(await buffers.Reader.ReadAsync(token), true);
                } while (received.ReadableBytes() != writeBuffer.ReadableBytes());

                Assert.Equal<ByteBuf>(writeBuffer, received);
                await server.CloseAsync(token);
                await client.CloseAsync(token);
                shutdown = group.ShutdownGracefullyAsync();
                Assert.False(buffers.Reader.TryPeek(out _));
            }
            finally
            {
                writeBuffer.Release();
                received.Release();
            }
        }
        finally
        {
            await (shutdown ?? group.ShutdownGracefullyAsync());
        }
    }

    private static async Task<ByteBuf> SendAndRecvMessage(IChannel client, ByteBuf writeBuffer,
            ChannelReader<ByteBuf> buffers, CancellationToken token)
    {
        await client.WriteAndFlushAsync(writeBuffer.RetainedDuplicate(), token);
        ByteBuf readBuffer = await buffers.ReadAsync(token);
        Assert.Equal(writeBuffer.ReadableBytes(), readBuffer.ReadableBytes());
        Assert.True(ByteBufUtil.Equals(writeBuffer, readBuffer));
        return readBuffer;
    }

    private sealed class BufferHandler(ChannelWriter<ByteBuf> buffers, ChannelWriter<IoUringBufferRingExhaustedEvent> events)
        : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            buffers.TryWrite((ByteBuf)msg);
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (events != null && evt is IoUringBufferRingExhaustedEvent exhausted)
            {
                events.TryWrite(exhausted);
            }
        }
    }

    [Fact]
    public async Task TestCloseEventLoopGroupWhileConnected()
    {
        LoadJNI();
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            var accepted = Channel.CreateUnbounded<IChannel>();
            IChannel server = await new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()
                    .ChildHandler(new AcceptedHandler(accepted.Writer)).BindAsync(0, token);
            IChannel client = await new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(server.LocalAddress(), token);

            await group.ShutdownGracefullyAsync();
            await client.CloseFuture();
            await server.CloseFuture();
            await (await accepted.Reader.ReadAsync(token)).CloseFuture();
            Assert.False(accepted.Reader.TryPeek(out _));
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }

    private sealed class AcceptedHandler(ChannelWriter<IChannel> accepted) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            accepted.TryWrite(ctx.Channel());
        }
    }

    [Fact]
    public void TestUseBufferClampsReadLargerThanEntryCapacity()
    {
        LoadJNI();

        // The bundle total spans more than one entry. Leave the remainder for the next bid.
        const int entrySize = 8;
        const short entries = 4;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, 2, entrySize, false);

        try
        {
            bufferRing.Initialize();
            int bundleTotal = entrySize * 2 + 1;
            ByteBuf buffer = bufferRing.UseBuffer(0, bundleTotal, true);

            try
            {
                Assert.Equal(entrySize, buffer.ReadableBytes());
            }
            finally
            {
                buffer.Release();
            }
        }
        finally
        {
            bufferRing.Close();
        }
    }

    [Fact]
    public void TestNextBidWrapsCorrectlyWithNonPowerOfTwoAllocatedBuffers()
    {
        LoadJNI();

        // Growth by batches of four can leave 12 buffers posted, so a bitmask cannot wrap the id.
        const short entries = 16;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, 4, 64, false);

        try
        {
            bufferRing.Initialize();
            Assert.Equal(4, bufferRing.AllocatedBuffers());

            Assert.Equal((short)4, bufferRing.NextBid(3, 12));
            Assert.Equal((short)0, bufferRing.NextBid(11, 12));
        }
        finally
        {
            bufferRing.Close();
        }
    }

    [Fact]
    public void TestNextBidUsesAllocatedBuffersSnapshotBeforeRingGrowsMidBundle()
    {
        LoadJNI();

        const short entries = 16;
        const int batchSize = 8;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, batchSize, 64, true);

        try
        {
            bufferRing.Initialize();
            Assert.Equal(8, bufferRing.AllocatedBuffers());

            // Simulate ENOBUFS. Expansion waits for all posted buffers to be consumed.
            Assert.True(bufferRing.Expand());

            for (short bid = 0; bid < 7; bid++)
            {
                bufferRing.UseBuffer(bid, 1, false).Release();
                Assert.Equal(8, bufferRing.AllocatedBuffers());
            }

            int allocatedBuffersBeforeUseBuffer = bufferRing.AllocatedBuffers();
            Assert.Equal(8, allocatedBuffersBeforeUseBuffer);

            bufferRing.UseBuffer(7, 1, false).Release();
            Assert.Equal(16, bufferRing.AllocatedBuffers());

            // The kernel filled the original eight slots. Slot 8 was never part of this bundle.
            Assert.Equal((short)0, bufferRing.NextBid(7, allocatedBuffersBeforeUseBuffer));
            Assert.Equal((short)8, bufferRing.NextBid(7, bufferRing.AllocatedBuffers()));
        }
        finally
        {
            bufferRing.Close();
        }
    }

    private static IoUringBufferRing RegisterBufferRing(Native.RingBuffer ringBuffer, short entries,
        int batchSize, int entrySize, bool batchAllocation)
    {
        var ringFd = ringBuffer.Fd;
        nint address = Native.IoUringRegisterBufRing(ringFd, entries, 1, 0);
        Assert.SkipUnless(address > 0, $"Expected a positive buffer ring address, got {address}.");

        return new IoUringBufferRing(ringFd, address, entries, batchSize, 1, false,
            new IoUringFixedBufferRingAllocator(entrySize), batchAllocation);
    }
}
