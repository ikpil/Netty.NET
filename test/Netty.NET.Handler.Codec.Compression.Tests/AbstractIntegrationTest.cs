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
using System.Security.Cryptography;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Test;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public abstract class AbstractIntegrationTest
{

    protected static readonly Random rand = Random.Shared;

    protected EmbeddedChannel encoder;
    protected EmbeddedChannel decoder;

    protected abstract EmbeddedChannel CreateEncoder();

    protected abstract EmbeddedChannel CreateDecoder();

    public virtual void InitChannels()
    {
        encoder = CreateEncoder();
        decoder = CreateDecoder();
    }

    public virtual void CloseChannels()
    {
        _ = encoder.CloseAsync();

        for (;;)
        {
            object msg = encoder.ReadOutbound();
            if (msg == null)
            {
                break;
            }

            ReferenceCountUtil.Release(msg);
        }

        _ = decoder.CloseAsync();

        for (;;)
        {
            object msg = decoder.ReadInbound();
            if (msg == null)
            {
                break;
            }

            ReferenceCountUtil.Release(msg);
        }
    }

    [Fact]
    public void TestEmpty()
    {
        TestIdentity(EmptyArrays.EMPTY_BYTES, true);
        TestIdentity(EmptyArrays.EMPTY_BYTES, false);
    }

    [Fact]
    public void TestOneByte()
    {
        byte[] data = { (byte) 'A' };
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestTwoBytes()
    {
        byte[] data = { (byte) 'B', (byte) 'A' };
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestRegular()
    {
        byte[] data = Encoding.UTF8.GetBytes("Netty is a NIO client server framework which enables " +
                "quick and easy development of network applications such as protocol " +
                "servers and clients.");
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestLargeRandom()
    {
        byte[] data = new byte[1024 * 1024];
        new Random(rand.Next()).NextBytes(data);
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestPartRandom()
    {
        byte[] data = new byte[10240];
        new Random(rand.Next()).NextBytes(data);

        for (int i = 0; i < 1024; i++)
        {
            data[i] = 2;
        }

        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestCompressible()
    {
        Random rng = new Random(rand.Next());
        byte[] data = new byte[10240];

        for (int i = 0; i < data.Length; i++)
        {
            data[i] = i % 4 != 0 ? (byte) 0 : (byte) rng.Next();
        }

        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestLongBlank()
    {
        byte[] data = new byte[102400];
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestLongSame()
    {
        byte[] data = new byte[102400];
        Array.Fill(data, (byte) 123);
        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    [Fact]
    public void TestSequential()
    {
        byte[] data = new byte[1024];

        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte) i;
        }

        TestIdentity(data, true);
        TestIdentity(data, false);
    }

    protected virtual void TestIdentity(byte[] data, bool heapBuffer)
    {
        InitChannels();
        ByteBuf @in = heapBuffer? Unpooled.WrappedBuffer(data) :
                Unpooled.DirectBuffer(data.Length).WriteBytes(data);
        CompositeByteBuf compressed = Unpooled.CompositeBuffer();
        CompositeByteBuf decompressed = Unpooled.CompositeBuffer();

        try
        {
            Assert.True(encoder.WriteOutbound(@in.Retain()));
            Assert.True(encoder.Finish());

            ByteBuf msg;

            while ((msg = encoder.ReadOutbound<ByteBuf>()) != null)
            {
                compressed.AddComponent(msg, true);
            }

            decoder.WriteInbound(compressed.Retain());
            Assert.False(compressed.IsReadable());

            while ((msg = decoder.ReadInbound<ByteBuf>()) != null)
            {
                decompressed.AddComponent(msg, true);
            }

            @in.ReaderIndex(0);
            Assert.Equal(@in, decompressed);
        }
        finally
        {
            compressed.Release();
            decompressed.Release();
            @in.Release();
            CloseChannels();
        }
    }

    // Hash the same stream in chunks. Calling the native hash once per byte would dominate this large transfer test.
    [Fact(Skip = DisabledForSlowLeakDetection.Reason, SkipType = typeof(DisabledForSlowLeakDetection),
        SkipWhen = nameof(DisabledForSlowLeakDetection.SlowLeakDetection))]
    public void TestHugeDecompress()
    {
        int chunkSize = 1024 * 1024;
        int numberOfChunks = 256;
        int memoryLimit = chunkSize * 128;
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        EmbeddedChannel compressChannel = CreateEncoder();
        ByteBuf compressed = compressChannel.Alloc().Buffer();
        byte[] chunk = new byte[chunkSize];

        for (int i = 0; i <= numberOfChunks; i++)
        {
            if (i < numberOfChunks)
            {
                ByteBuf @in = compressChannel.Alloc().Buffer(chunkSize);

                for (int j = 0; j < chunkSize; j++)
                {
                    byte byteValue = (byte) (i + (j & 0xA0));
                    chunk[j] = byteValue;
                }

                @in.WriteBytes(chunk);
                digest.AppendData(chunk);
                compressChannel.WriteOutbound(@in);
            }
            else
            {
#pragma warning disable xUnit1051 // The source's close() observes no cancellation; the EmbeddedChannel closes synchronously.
                _ = compressChannel.CloseAsync();
#pragma warning restore xUnit1051
            }

            while (true)
            {
                ByteBuf buf = compressChannel.ReadOutbound<ByteBuf>();
                if (buf == null)
                {
                    break;
                }

                compressed.WriteBytes(buf);
                buf.Release();
            }
        }

        byte[] expectedData = digest.GetHashAndReset();

        using PooledByteBufAllocator allocator = new PooledByteBufAllocator(false);

        HugeDecompressIncomingHandler endHandler = new HugeDecompressIncomingHandler(memoryLimit, digest);
        EmbeddedChannel decompressChannel = CreateDecoder();
        decompressChannel.Pipeline().AddLast(endHandler);
        decompressChannel.Config().SetAllocator(allocator);
        decompressChannel.WriteInbound(compressed);
        decompressChannel.FinishAndReleaseAll();
        Assert.Equal((long) chunkSize * numberOfChunks, endHandler.total);
        Assert.Equal(expectedData, digest.GetHashAndReset());
    }

    private sealed class HugeDecompressIncomingHandler : ChannelInboundHandlerAdapter
    {
        internal readonly int memoryLimit;
        internal readonly IncrementalHash digest;
        internal long total;

        internal HugeDecompressIncomingHandler(int memoryLimit, IncrementalHash digest)
        {
            this.memoryLimit = memoryLimit;
            this.digest = digest;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ByteBuf buf = (ByteBuf) msg;
            total += buf.ReadableBytes();

            try
            {
                foreach (ReadOnlyMemory<byte> segment in buf.AsReadOnlySequence(buf.ReaderIndex(), buf.ReadableBytes()))
                {
                    digest.AppendData(segment.Span);
                }

                PooledByteBufAllocator allocator = (PooledByteBufAllocator) ctx.Alloc();
                Assert.True(allocator.Metric().UsedHeapMemory() < memoryLimit);
                Assert.True(allocator.Metric().UsedDirectMemory() < memoryLimit);
            }
            finally
            {
                buf.Release();
            }
        }
    }
}
