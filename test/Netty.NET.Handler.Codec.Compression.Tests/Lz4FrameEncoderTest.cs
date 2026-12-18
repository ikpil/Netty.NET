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
using System.IO;
using System.IO.Hashing;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using K4os.Compression.LZ4;
using Moq;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class Lz4FrameEncoderTest : AbstractEncoderTest
{
    private const int NonallocatableSize = 1;
    private readonly IChannelHandlerContext _ctx;
    private readonly Mock<ByteBuf> _buffer = new Mock<ByteBuf>(MockBehavior.Default, 0);

    public Lz4FrameEncoderTest()
    {
        var ctx = new Mock<IChannelHandlerContext>();
        ctx.Setup(c => c.Alloc()).Returns(IByteBufAllocator.Default);
        _ctx = ctx.Object;
    }

    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new Lz4FrameEncoder());
    }

    protected override ByteBuf Decompress(ByteBuf compressed, int originalLength)
    {
        byte[] decompressed = new byte[originalLength];
        using var input = new ByteBufInputStream(compressed, true);
        using var lz4Is = new MemoryStream();
        ReadBlocks(input, lz4Is);
        lz4Is.Position = 0;
        int remaining = originalLength;

        while (remaining > 0)
        {
            int read = lz4Is.Read(decompressed, originalLength - remaining, remaining);

            if (read > 0)
            {
                remaining -= read;
            }
            else
            {
                break;
            }
        }

        Assert.Equal(-1, lz4Is.ReadByte());
        return Unpooled.WrappedBuffer(decompressed);
    }

    // K4os handles raw blocks. Read the lz4-java framing independently of Lz4FrameDecoder.
    private static void ReadBlocks(Stream input, Stream output)
    {
        using var reader = new BinaryReader(input);

        while (true)
        {
            Assert.True(reader.ReadBytes(8).AsSpan().SequenceEqual("LZ4Block"u8));
            int token = reader.ReadByte();
            int compressedLength = reader.ReadInt32();
            int length = reader.ReadInt32();
            uint checksum = reader.ReadUInt32();

            if (length == 0 && compressedLength == 0)
            {
                Assert.Equal(0u, checksum);
                return;
            }

            Assert.InRange(length, 1, 1 << (10 + (token & 15)));
            byte[] block = new byte[length];

            if ((token & 0xF0) == 0x10)
            {
                Assert.Equal(length, compressedLength);
                input.ReadExactly(block);
            }
            else
            {
                Assert.Equal(0x20, token & 0xF0);
                byte[] encoded = reader.ReadBytes(compressedLength);
                Assert.Equal(length, LZ4Codec.Decode(encoded, block));
            }

            Assert.Equal(checksum, XxHash32.HashToUInt32(block, unchecked((int)0x9747b28c)) & 0x0FFFFFFF);
            output.Write(block);
        }
    }

    [Fact]
    public void TestAllocateDirectBuffer()
    {
        const int blockSize = 100;
        TestAllocateBuffer(blockSize, blockSize - 13, true);
        TestAllocateBuffer(blockSize, blockSize * 5, true);
        TestAllocateBuffer(blockSize, NonallocatableSize, true);
    }

    [Fact]
    public void TestAllocateHeapBuffer()
    {
        const int blockSize = 100;
        TestAllocateBuffer(blockSize, blockSize - 13, false);
        TestAllocateBuffer(blockSize, blockSize * 5, false);
        TestAllocateBuffer(blockSize, NonallocatableSize, false);
    }

    private void TestAllocateBuffer(int blockSize, int bufSize, bool preferDirect)
    {
        ByteBuf @in = IByteBufAllocator.Default.Buffer(bufSize, bufSize);
        @in.WriterIndex(@in.Capacity());
        ByteBuf @out = null;
        TestEncoder encoder = NewEncoder(blockSize, Lz4FrameEncoder.DefaultMaxEncodeSize);

        try
        {
            @out = encoder.AllocateBuffer(_ctx, @in, preferDirect);
            Assert.NotNull(@out);

            if (NonallocatableSize == bufSize)
            {
                Assert.False(@out.IsWritable());
            }
            else
            {
                Assert.True(@out.WritableBytes() > 0);

                if (!preferDirect)
                {
                    Assert.False(@out.IsDirect());
                }
            }
        }
        finally
        {
            @in.Release();
            @out?.Release();
            encoder.HandlerRemoved(_ctx);
        }
    }

    [Fact]
    public void TestAllocateDirectBufferExceedMaxEncodeSize()
    {
        const int maxEncodeSize = 1024;
        TestEncoder encoder = NewEncoder(DefaultBlockSize, maxEncodeSize);
        int inputBufferSize = maxEncodeSize * 10;
        ByteBuf buf = IByteBufAllocator.Default.Buffer(inputBufferSize, inputBufferSize);

        try
        {
            buf.WriterIndex(inputBufferSize);
            Assert.ThrowsAny<EncoderException>(() => encoder.AllocateBuffer(_ctx, buf, false));
        }
        finally
        {
            buf.Release();
            encoder.HandlerRemoved(_ctx);
        }
    }

    private TestEncoder NewEncoder(int blockSize, int maxEncodeSize)
    {
        var checksum = new Lz4XXHash32(DefaultSeed);
        var encoder = new TestEncoder(blockSize, checksum, maxEncodeSize);
        encoder.HandlerAdded(_ctx);
        return encoder;
    }

    // C# protected methods are inaccessible to other types in the same namespace.
    private sealed class TestEncoder(int blockSize, Lz4XXHash32 checksum, int maxEncodeSize)
        : Lz4FrameEncoder(DefaultFactory, true, blockSize, checksum, maxEncodeSize)
    {
        public new ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf msg, bool preferDirect)
        {
            return base.AllocateBuffer(ctx, msg, preferDirect);
        }
    }

    [Fact]
    public void TestAllocateOnHeapBufferOverflowsOutputSize()
    {
        const int maxEncodeSize = int.MaxValue;
        TestEncoder encoder = NewEncoder(DefaultBlockSize, maxEncodeSize);
        _buffer.Setup(b => b.ReadableBytes()).Returns(maxEncodeSize);
        _buffer.Object.WriterIndex(maxEncodeSize);

        try
        {
            Assert.ThrowsAny<EncoderException>(() => encoder.AllocateBuffer(_ctx, _buffer.Object, false));
        }
        finally
        {
            encoder.HandlerRemoved(_ctx);
        }
    }

    [Fact]
    public void TestFlush()
    {
        var encoder = new Lz4FrameEncoder();
        var channel = new EmbeddedChannel(encoder);
        int size = 27;
        ByteBuf buf = IByteBufAllocator.Default.Buffer(size, size);
        buf.WriterIndex(size);

        Assert.Equal(0, encoder.GetBackingBuffer().ReadableBytes());
        _ = channel.WriteAsync(buf, TestContext.Current.CancellationToken);
        Assert.Empty(channel.OutboundMessages());
        Assert.Equal(size, encoder.GetBackingBuffer().ReadableBytes());

        channel.Flush();
        Assert.True(channel.Finish());
        Assert.True(channel.ReleaseOutbound());
        Assert.False(channel.ReleaseInbound());
    }

    [Fact]
    public void TestAllocatingAroundBlockSize()
    {
        int blockSize = 100;
        Lz4FrameEncoder encoder = NewEncoder(blockSize, Lz4FrameEncoder.DefaultMaxEncodeSize);
        // Release the mock context's heap buffer before the real pipeline installs its own.
        encoder.HandlerRemoved(_ctx);
        var channel = new EmbeddedChannel(encoder);
        int size = blockSize - 1;
        ByteBuf buf = IByteBufAllocator.Default.Buffer(size, size);
        buf.WriterIndex(size);

        Assert.Equal(0, encoder.GetBackingBuffer().ReadableBytes());
        _ = channel.WriteAsync(buf, TestContext.Current.CancellationToken);
        Assert.Equal(size, encoder.GetBackingBuffer().ReadableBytes());

        int nextSize = size - 1;
        buf = IByteBufAllocator.Default.Buffer(nextSize, nextSize);
        buf.WriterIndex(nextSize);
        _ = channel.WriteAsync(buf, TestContext.Current.CancellationToken);
        Assert.Equal(size + nextSize - blockSize, encoder.GetBackingBuffer().ReadableBytes());

        channel.Flush();
        Assert.Equal(0, encoder.GetBackingBuffer().ReadableBytes());
        Assert.True(channel.Finish());
        Assert.True(channel.ReleaseOutbound());
        Assert.False(channel.ReleaseInbound());
    }

    [Fact(Timeout = 3000)]
    public async Task WritingAfterClosedChannelDoesNotNPE()
    {
        var group = new MultiThreadIoEventLoopGroup(2, NioIoHandler.NewFactory());
        IChannel serverChannel = null;
        IChannel clientChannel = null;
        var latch = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var sb = new ServerBootstrap();
            sb.Group(group);
            sb.Channel<NioServerSocketChannel>();
            sb.ChildHandler(new ActionChannelInitializer<IChannel>(_ =>
            {
            }));

            var bs = new Bootstrap();
            bs.Group(group);
            bs.Channel<NioSocketChannel>();
            bs.Handler(new ActionChannelInitializer<IChannel>(ch =>
            {
                ch.Pipeline().AddLast(new Lz4FrameEncoder());
            }));

            serverChannel = await sb.BindAsync(new IPEndPoint(IPAddress.Any, 0), TestContext.Current.CancellationToken);
            clientChannel = await bs.ConnectAsync(serverChannel.LocalAddress(), TestContext.Current.CancellationToken);
            IChannel finalClientChannel = clientChannel;

            clientChannel.EventLoop().Execute(() =>
            {
                _ = finalClientChannel.CloseAsync();
                int size = 27;
                ByteBuf buf = IByteBufAllocator.Default.Buffer(size, size);
                Task write = finalClientChannel.WriteAndFlushAsync(buf.WriterIndex(buf.WriterIndex() + size));
                _ = write.ContinueWith(t => latch.SetResult(t.Exception?.InnerException),
                    TaskContinuationOptions.ExecuteSynchronously);
            });

            Exception writeFailCause = await latch.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(writeFailCause);
            Exception writeFailCauseCause = writeFailCause.InnerException;

            if (writeFailCauseCause != null)
            {
                Assert.IsNotAssignableFrom<NullReferenceException>(writeFailCauseCause);
            }
        }
        finally
        {
            if (serverChannel != null)
            {
                _ = serverChannel.CloseAsync(CancellationToken.None);
            }

            if (clientChannel != null)
            {
                _ = clientChannel.CloseAsync(CancellationToken.None);
            }

            _ = group.ShutdownGracefullyAsync();
        }
    }
}
