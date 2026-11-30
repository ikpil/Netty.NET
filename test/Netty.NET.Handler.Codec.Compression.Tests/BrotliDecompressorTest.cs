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
using SystemBrotliEncoder = System.IO.Compression.BrotliEncoder;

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
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void HighlyCompressibleData(int chunkSize)
    {
        byte[] original = new byte[512 * 1024];
        byte[] compressed = new byte[1024];
        Assert.True(SystemBrotliEncoder.TryCompress(
                original, compressed, out int written, 5, 10));

        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        int totalOutput = 0;
        for (int i = 0; i < written; i += chunkSize)
        {
            Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
            int length = Math.Min(chunkSize, written - i);
            decompressor.AddInput(Unpooled.WrappedBuffer(compressed, i, length));

            while (decompressor.GetStatus() == IDecompressor.Status.NEED_OUTPUT)
            {
                ByteBuf output = decompressor.TakeOutput();
                try
                {
                    totalOutput += output.ReadableBytes();
                    Assert.Equal(-1, output.ForEachByte(indexedByte => indexedByte == 0));
                }
                finally
                {
                    output.Release();
                }
            }
        }

        Assert.Equal(IDecompressor.Status.COMPLETE, decompressor.GetStatus());
        Assert.Equal(original.Length, totalOutput);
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
