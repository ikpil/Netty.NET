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

namespace Netty.NET.Handler.Codec.Compression.Tests;

// The using statement sits inside the try so the decompressor closes before the finally block runs.
public class BrotliDecompressorTest : AbstractDecompressorTest
{
    protected override IChannelHandler CreateCompressor()
    {
        return new BrotliEncoder();
    }

    protected override IDecompressor.AbstractDecompressorBuilder CreateDecompressor()
    {
        return BrotliDecompressor.CreateBuilder();
    }

    [Fact]
    public void ReportsOutputBeforeMoreInput()
    {
        ByteBuf[] data = LargeData();

        try
        {
            using (IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default))
            {
                Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
                decompressor.AddInput(data[0]);
                data[0] = null;

                Assert.Equal(IDecompressor.Status.NEED_OUTPUT, decompressor.GetStatus());
                decompressor.TakeOutput().Release();
            }
        }
        finally
        {
            foreach (ByteBuf buffer in data)
            {
                if (buffer != null)
                {
                    buffer.Release();
                }
            }
        }
    }

    [Theory]
    [InlineData(524288, 18, 1000000)]
    [InlineData(524288, 18, 1)]
    [InlineData(100000, 10, 1000000)]
    [InlineData(100000, 10, 1)]
    [InlineData(1048576, 10, 1000000)]
    [InlineData(1048576, 10, 3)]
    public void HighlyCompressibleData(int length, int window, int chunkSize)
    {
        // A long run of zeros can require many windows of output after all input is consumed.
        byte[] compressed = BrotliDecoderTest.CompressZeros(length, window);
        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        long decompressedLength = 0;
        for (int i = 0; i < compressed.Length; i += chunkSize)
        {
            Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
            int count = Math.Min(chunkSize, compressed.Length - i);
            decompressor.AddInput(Unpooled.WrappedBuffer(compressed, i, count));
            decompressedLength += DrainZeros(decompressor);
        }

        if (decompressor.GetStatus() == IDecompressor.Status.NEED_INPUT)
        {
            decompressor.EndOfInput();
            decompressedLength += DrainZeros(decompressor);
        }

        Assert.Equal(IDecompressor.Status.COMPLETE, decompressor.GetStatus());
        Assert.Equal(length, decompressedLength);
    }

    [Fact]
    public void TruncatedHighlyCompressibleData()
    {
        byte[] compressed = BrotliDecoderTest.CompressZeros(1048576, 10);
        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);

        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        decompressor.AddInput(Unpooled.WrappedBuffer(compressed, 0, compressed.Length - 1));
        DrainZeros(decompressor);
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        Assert.Throws<DecompressionException>(decompressor.EndOfInput);
    }

    private static long DrainZeros(IDecompressor decompressor)
    {
        long length = 0;
        while (decompressor.GetStatus() == IDecompressor.Status.NEED_OUTPUT)
        {
            ByteBuf output = decompressor.TakeOutput();
            try
            {
                Assert.Equal(-1, output.ForEachByte(value => value == 0));
                length += output.ReadableBytes();
            }
            finally
            {
                output.Release();
            }
        }

        return length;
    }

    [Fact]
    public void EndOfInputRejectsTruncatedStream()
    {
        ByteBuf[] data = SmallData();
        ByteBuf truncated = data[0].ReadRetainedSlice(data[0].ReadableBytes() - 1);

        try
        {
            using (IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default))
            {
                Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
                decompressor.AddInput(truncated);
                truncated = null;

                while (decompressor.GetStatus() == IDecompressor.Status.NEED_OUTPUT)
                {
                    decompressor.TakeOutput().Release();
                }

                Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
                Assert.Throws<DecompressionException>(decompressor.EndOfInput);
            }
        }
        finally
        {
            if (truncated != null)
            {
                truncated.Release();
            }

            foreach (ByteBuf buffer in data)
            {
                buffer.Release();
            }
        }
    }
}
