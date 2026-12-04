/*
 * Copyright 2021 The Netty Project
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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class ZstdCodecTest
{
    [Fact]
    public void TestFrameWithWindowLogAboveCapIsRejected()
    {
        byte[] payload = Payload(256 * 1024);
        byte[] compressed = Compress(payload, 21);
        var channel = new EmbeddedChannel(new ZstdDecoder(4 * 1024 * 1024, 15));

        try
        {
            Assert.Throws<DecompressionException>(() =>
            {
                channel.WriteInbound(Unpooled.WrappedBuffer(compressed));
            });
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestFrameWithWindowLogWithinCapIsAccepted()
    {
        byte[] payload = Payload(256 * 1024);
        byte[] compressed = Compress(payload, 18);

        AssertDecoded(payload, compressed, new ZstdDecoder(4 * 1024 * 1024, 20), 4 * 1024 * 1024);
    }

    [Fact]
    public void WindowLimitAppliesToConcatenatedFrames()
    {
        byte[] smallFrame = Compress(new byte[32], 15);
        byte[] largeFrame = Compress(Payload(256 * 1024), 21);
        var channel = new EmbeddedChannel(new ZstdDecoder(4 * 1024 * 1024, 15));

        try
        {
            Assert.Throws<DecompressionException>(() =>
            {
                channel.WriteInbound(Unpooled.WrappedBuffer(smallFrame, largeFrame));
            });
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestDecompressLargeFrameWhenUnlimited()
    {
        byte[] payload = Payload(1024 * 1024);
        using var compressor = new Compressor();
        byte[] compressed = compressor.Wrap(payload).ToArray();

        AssertDecoded(payload, compressed, new ZstdDecoder(0), CompressionUtil.DEFAULT_MAX_FORWARD_BYTES);
    }

    [Fact]
    public void TestFrameContentSizeDoesNotDriveAllocationWhenUnlimited()
    {
        const int maxForwardBytes = ZstdDecoder.DEFAULT_OUTPUT_BUFFER_SIZE;
        byte[] payload = new byte[2 * maxForwardBytes];
        using var compressor = new Compressor();
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_contentSizeFlag, 1);
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        byte[] frame = compressor.Wrap(payload).ToArray();
        Assert.Equal((ulong) payload.Length, Decompressor.GetDecompressedSize(frame.AsSpan()));
        frame[^1] ^= 1;

        var allocator = new RecordingOutputAllocator(maxForwardBytes);
        var decoder = new ZstdDecoder(0, ZstdDecoder.DEFAULT_MAX_WINDOW_LOG, maxForwardBytes);
        var channel = new EmbeddedChannel(decoder);
        channel.Config().SetAllocator(allocator);
        try
        {
            Assert.Throws<DecompressionException>(() => channel.WriteInbound(Unpooled.WrappedBuffer(frame)));
            Assert.InRange(allocator.MaxRequestedCapacity, 1, maxForwardBytes);
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TestDecompressWhenUnlimitedWithNonPositiveDefaultMaxForwardBytes(int defaultMaxForwardBytes)
    {
        byte[] payload = Payload(1024 * 1024);
        using var compressor = new Compressor();
        byte[] compressed = compressor.Wrap(payload).ToArray();
        var decoder = new ZstdDecoder(0, ZstdDecoder.DEFAULT_MAX_WINDOW_LOG, defaultMaxForwardBytes);

        AssertDecoded(payload, compressed, decoder, ZstdDecoder.DEFAULT_OUTPUT_BUFFER_SIZE);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlockFramesRoundTripAcrossFragmentedInput(bool direct)
    {
        byte[] expected = new byte[256 * 1024 + 9];
        expected.AsSpan().Fill(0x41);
        expected[^1] = 0x42;

        var encoder = new EmbeddedChannel(new ZstdEncoder(16 * 1024, int.MaxValue));
        var decoder = new EmbeddedChannel(new ZstdDecoder(127));
        ByteBuf input = direct ? Unpooled.DirectBuffer(expected.Length) : Unpooled.Buffer(expected.Length);

        try
        {
            input.WriteBytes(expected);
            Assert.True(encoder.WriteOutbound(input));
            ByteBuf compressed = encoder.ReadOutbound<ByteBuf>();
            try
            {
                while (compressed.IsReadable())
                {
                    int length = Math.Min(compressed.ReadableBytes(), 17);
                    decoder.WriteInbound(compressed.ReadRetainedSlice(length));
                }
            }
            finally
            {
                compressed.Release();
            }

            Assert.Equal(expected, ReadDecoded(decoder, 127));
            Assert.Equal(0, input.RefCnt());
        }
        finally
        {
            encoder.FinishAndReleaseAll();
            decoder.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void DecoderIgnoresSkippableFramesAndReadsChecksums()
    {
        byte[] expected = Payload(4096);
        using var compressor = new Compressor();
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);

        byte[] first = compressor.Wrap(expected.AsSpan(0, 2048)).ToArray();
        byte[] second = compressor.Wrap(expected.AsSpan(2048)).ToArray();
        byte[] skippable = { 0x50, 0x2a, 0x4d, 0x18, 3, 0, 0, 0, 1, 2, 3 };
        var decoder = new EmbeddedChannel(new ZstdDecoder(513));

        try
        {
            Assert.True(decoder.WriteInbound(Unpooled.WrappedBuffer(first, skippable, second)));
            Assert.Equal(expected, ReadDecoded(decoder, 513));
        }
        finally
        {
            decoder.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestCompressionOfTinyData()
    {
        var encoder = new EmbeddedChannel(new ZstdEncoder());

        try
        {
            Assert.True(encoder.WriteOutbound(Unpooled.WrappedBuffer("Hello, World"u8.ToArray())));
            Assert.True(encoder.Finish());

            ByteBuf compressed = encoder.ReadOutbound<ByteBuf>();
            try
            {
                Assert.True(compressed.ReadableBytes() > 0);
            }
            finally
            {
                compressed.Release();
            }

            Assert.Null(encoder.ReadOutbound());
        }
        finally
        {
            encoder.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void MaxEncodeSizeRejectsAndReleasesInput()
    {
        var encoder = new EmbeddedChannel(new ZstdEncoder(64, 32));
        ByteBuf input = Unpooled.WrappedBuffer(new byte[64]);

        try
        {
            Assert.Throws<EncoderException>(() =>
            {
                encoder.WriteOutbound(input);
            });
            Assert.Equal(0, input.RefCnt());
            Assert.Null(encoder.ReadOutbound());
        }
        finally
        {
            encoder.FinishAndReleaseAll();
        }
    }

    private static byte[] Payload(int size)
    {
        byte[] payload = new byte[size];
        new Random(12345).NextBytes(payload);

        return payload;
    }

    private static byte[] Compress(byte[] payload, int windowLog)
    {
        using var compressor = new Compressor();
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog, windowLog);

        return compressor.Wrap(payload).ToArray();
    }

    private static void AssertDecoded(byte[] expected, byte[] compressed, ZstdDecoder decoder, int maxOutputSize)
    {
        var channel = new EmbeddedChannel(decoder);

        try
        {
            Assert.True(channel.WriteInbound(Unpooled.WrappedBuffer(compressed)));
            Assert.Equal(expected, ReadDecoded(channel, maxOutputSize));
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    private static byte[] ReadDecoded(EmbeddedChannel channel, int maxOutputSize)
    {
        using var result = new MemoryStream();
        while (channel.ReadInbound<ByteBuf>() is { } chunk)
        {
            try
            {
                Assert.InRange(chunk.ReadableBytes(), 1, maxOutputSize);
                foreach (ReadOnlyMemory<byte> segment in chunk.ReadableSequence)
                {
                    result.Write(segment.Span);
                }
            }
            finally
            {
                chunk.Release();
            }
        }

        return result.ToArray();
    }

    private sealed class RecordingOutputAllocator(int limit) : AbstractByteBufAllocator(false)
    {
        internal int MaxRequestedCapacity { get; private set; }

        public override bool IsDirectBufferPooled()
        {
            return false;
        }

        protected override ByteBuf NewHeapBuffer(int initialCapacity, int maxCapacity)
        {
            MaxRequestedCapacity = Math.Max(MaxRequestedCapacity, initialCapacity);
            if (initialCapacity > limit)
            {
                throw new InvalidOperationException($"Requested {initialCapacity} bytes with a limit of {limit}.");
            }

            return Unpooled.Buffer(initialCapacity, maxCapacity);
        }

        protected override ByteBuf NewDirectBuffer(int initialCapacity, int maxCapacity)
        {
            return Unpooled.DirectBuffer(initialCapacity, maxCapacity);
        }
    }
}
