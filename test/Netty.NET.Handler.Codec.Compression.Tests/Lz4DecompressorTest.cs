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
using System.Numerics;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.IDecompressor.Status;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class Lz4DecompressorTest : AbstractDecompressorTest
{
    private const int DefaultMaxDecompressedLength = 256 * 1024;

    protected override IChannelHandler CreateCompressor()
    {
        return new Lz4FrameEncoder();
    }

    protected override IDecompressor.AbstractDecompressorBuilder CreateDecompressor()
    {
        return Lz4FrameDecompressor.CreateBuilder();
    }

    [Fact]
    public void TestFactoryRejectsNull()
    {
        Assert.ThrowsAny<ArgumentNullException>(() => Lz4FrameDecompressor.CreateBuilder().Factory(null));
    }

    [Fact]
    public void TestDefaultMaxDecompressedLength()
    {
        AssertRejectsDecompressedLength(
            Lz4FrameDecompressor.CreateBuilder(), DefaultMaxDecompressedLength + 1);
    }

    [Fact]
    public void TestCustomMaxDecompressedLength()
    {
        AssertAcceptsDecompressedLength(
            Lz4FrameDecompressor.CreateBuilder().MaxDecompressedLength(DefaultMaxDecompressedLength + 1),
            DefaultMaxDecompressedLength + 1);
    }

    [Fact]
    public void TestZeroMaxDecompressedLengthAllowsFormatMaximum()
    {
        AssertAcceptsDecompressedLength(
            Lz4FrameDecompressor.CreateBuilder().MaxDecompressedLength(0), MaxBlockSize);
    }

    [Fact]
    public void TestInvalidMaxDecompressedLength()
    {
        Assert.ThrowsAny<ArgumentException>(
            () => Lz4FrameDecompressor.CreateBuilder().MaxDecompressedLength(-1));
        Assert.ThrowsAny<ArgumentException>(
            () => Lz4FrameDecompressor.CreateBuilder().MaxDecompressedLength(MaxBlockSize + 1));
    }

    [Fact]
    public void TestRejectsCompressedDataBeyondDeclaredLength()
    {
        ByteBuf input = Unpooled.Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed);
        input.WriteIntLE(1);
        input.WriteIntLE(8);
        input.WriteIntLE(0);
        input.WriteByte(0x80);
        input.WriteZero(8);

        using (IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default))
        {
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());
            decompressor.AddInput(input);
            Assert.Equal(NEED_OUTPUT, decompressor.GetStatus());

            Assert.ThrowsAny<DecompressionException>(() =>
            {
                ByteBuf output = decompressor.TakeOutput();
                output.Release();
            });
        }
    }

    [Fact]
    public void TestRejectsDecompressedLengthMismatch()
    {
        ByteBuf input = Unpooled.Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed);
        input.WriteIntLE(2);
        input.WriteIntLE(8);
        input.WriteIntLE(0);
        input.WriteByte(0x10);
        input.WriteByte(0);

        using (IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default))
        {
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());
            decompressor.AddInput(input);
            Assert.Equal(NEED_OUTPUT, decompressor.GetStatus());

            Assert.ThrowsAny<DecompressionException>(() =>
            {
                ByteBuf output = decompressor.TakeOutput();
                output.Release();
            });
        }
    }

    [Fact]
    public void TestRejectsTruncatedHeader()
    {
        ByteBuf input = Unpooled.Buffer();
        input.WriteLong(MagicNumber);

        AssertRejectsTruncatedInput(input);
    }

    [Fact]
    public void TestRejectsTruncatedBlock()
    {
        ByteBuf input = Unpooled.Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed);
        input.WriteIntLE(2);
        input.WriteIntLE(8);
        input.WriteIntLE(0);
        input.WriteByte(0x10);

        AssertRejectsTruncatedInput(input);
    }

    private void AssertRejectsTruncatedInput(ByteBuf input)
    {
        using (IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default))
        {
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());
            decompressor.AddInput(input);
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());

            Assert.ThrowsAny<DecompressionException>(decompressor.EndOfInput);
        }
    }

    private static void AssertRejectsDecompressedLength(IDecompressor.AbstractDecompressorBuilder builder,
        int decompressedLength)
    {
        using (IDecompressor decompressor = builder.Build(IByteBufAllocator.Default))
        {
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());

            Assert.ThrowsAny<DecompressionException>(
                () => decompressor.AddInput(CompressedBlockHeader(decompressedLength)));
        }
    }

    private static void AssertAcceptsDecompressedLength(IDecompressor.AbstractDecompressorBuilder builder,
        int decompressedLength)
    {
        using (IDecompressor decompressor = builder.Build(IByteBufAllocator.Default))
        {
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());
            decompressor.AddInput(CompressedBlockHeader(decompressedLength));
            Assert.Equal(NEED_INPUT, decompressor.GetStatus());
        }
    }

    private static ByteBuf CompressedBlockHeader(int decompressedLength)
    {
        int compressionLevel = 32 - BitOperations.LeadingZeroCount((uint)(decompressedLength - 1));
        ByteBuf input = Unpooled.Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed | (compressionLevel - CompressionLevelBase));
        input.WriteIntLE(1);
        input.WriteIntLE(decompressedLength);
        input.WriteIntLE(0);
        return input;
    }
}
