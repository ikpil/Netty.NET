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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class ZstdDecompressorTest : AbstractDecompressorTest
{
    protected override IChannelHandler CreateCompressor()
    {
        return new ZstdEncoder();
    }

    protected override IDecompressor.AbstractDecompressorBuilder CreateDecompressor()
    {
        return ZstdDecompressor.CreateBuilder();
    }

    [Fact]
    public void AddInputReleasesEmptyBuffer()
    {
        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        ByteBuf empty = Unpooled.Buffer(0);

        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        decompressor.AddInput(empty);
        Assert.Equal(0, empty.RefCnt());
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
    }

    [Fact]
    public void TestFrameWithWindowLogAboveCapIsRejected()
    {
        // Incompressible data keeps the effective window from shrinking to a size that would pass the cap.
        byte[] payload = new byte[256 * 1024];
        new Random(12345).NextBytes(payload);
        byte[] compressed = CompressWithWindowLog(payload, 21);

        Assert.Throws<DecompressionException>(() =>
        {
            Decompress(compressed, 15);
        });
    }

    [Fact]
    public void TestFrameWithWindowLogWithinCapIsAccepted()
    {
        byte[] payload = new byte[256 * 1024];
        new Random(12345).NextBytes(payload);
        byte[] compressed = CompressWithWindowLog(payload, 18);

        Assert.Equal(payload, Decompress(compressed, 20));
    }

    [Fact]
    public void TestTruncatedFrameIsRejectedAfterEndOfInput()
    {
        byte[] payload = new byte[256 * 1024];
        new Random(12345).NextBytes(payload);
        byte[] compressed = CompressWithWindowLog(payload, 18);
        using IDecompressor decompressor = ZstdDecompressor.CreateBuilder().MaxWindowLog(20)
            .Build(IByteBufAllocator.Default);

        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        decompressor.AddInput(Unpooled.WrappedBuffer(compressed, 0, compressed.Length - 1));

        while (decompressor.GetStatus() == IDecompressor.Status.NEED_OUTPUT)
        {
            decompressor.TakeOutput().Release();
        }

        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        Assert.Throws<DecompressionException>(decompressor.EndOfInput);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TestDecompressWithNonPositiveDefaultMaxForwardBytes(int defaultMaxForwardBytes)
    {
        byte[] payload = new byte[1024 * 1024];
        new Random(12345).NextBytes(payload);

        using var compressor = new Compressor();
        byte[] compressed = compressor.Wrap(payload).ToArray();
        ByteBuf output = Unpooled.Buffer();

        try
        {
            using IDecompressor decompressor = new DefensiveDecompressor(new ZstdDecompressor(
                ZstdDecompressor.CreateBuilder(), IByteBufAllocator.Default, defaultMaxForwardBytes));

            Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
            decompressor.AddInput(Unpooled.WrappedBuffer(compressed));

            // The body takes 16 outputs of 64 KiB, so the bound only stops a decompressor that makes no progress.
            for (int i = 0; i < 1024 && decompressor.GetStatus() == IDecompressor.Status.NEED_OUTPUT; i++)
            {
                ByteBuf buffer = decompressor.TakeOutput();

                try
                {
                    Assert.InRange(buffer.ReadableBytes(), 1, ZstdDecoder.DEFAULT_OUTPUT_BUFFER_SIZE);
                    output.WriteBytes(buffer);
                }
                finally
                {
                    buffer.Release();
                }
            }

            Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
            decompressor.EndOfInput();
            Assert.Equal(IDecompressor.Status.COMPLETE, decompressor.GetStatus());

            byte[] actual = new byte[output.ReadableBytes()];
            output.ReadBytes(actual);
            Assert.Equal(payload, actual);
        }
        finally
        {
            output.Release();
        }
    }

    private static byte[] Decompress(byte[] compressed, int maxWindowLog)
    {
        using IDecompressor decompressor = ZstdDecompressor.CreateBuilder().MaxWindowLog(maxWindowLog)
            .Build(IByteBufAllocator.Default);

        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        decompressor.AddInput(Unpooled.WrappedBuffer(compressed));
        ByteBuf output = ReadDecompressed(decompressor);

        try
        {
            byte[] bytes = new byte[output.ReadableBytes()];
            output.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            output.Release();
        }
    }

    private static byte[] CompressWithWindowLog(byte[] payload, int windowLog)
    {
        using var compressor = new Compressor();
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog, windowLog);

        return compressor.Wrap(payload).ToArray();
    }
}
