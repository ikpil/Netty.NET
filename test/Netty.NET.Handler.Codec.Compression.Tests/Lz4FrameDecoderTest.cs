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
using System.Numerics;
using K4os.Compression.LZ4;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class Lz4FrameDecoderTest : AbstractDecoderTest
{
    private static readonly byte[] Data =
    {
        0x4C, 0x5A, 0x34, 0x42, 0x6C, 0x6F, 0x63, 0x6B,  // magic bytes
        0x16,                                            // token
        0x05, 0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00,  // compr. and decompr. length
        0x86, 0xE4, 0x79, 0x0F,                          // checksum
        0x4E, 0x65, 0x74, 0x74, 0x79,                    // data
        0x4C, 0x5A, 0x34, 0x42, 0x6C, 0x6F, 0x63, 0x6B,  // magic bytes
        0x16,                                            // token
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,  // last empty block
        0x00, 0x00, 0x00, 0x00
    };

    protected override EmbeddedChannel CreateChannel()
    {
        // Reject the 32 MiB block in TestTooLargeDecompressedLength.
        return new EmbeddedChannel(new Lz4FrameDecoder(true, 31 * 1024 * 1024));
    }

    [Fact]
    public void TestRejectsCompressedDataBeyondDeclaredLength()
    {
        EmbeddedChannel decoder = new EmbeddedChannel(new Lz4FrameDecoder(false));
        ByteBuf input = decoder.Alloc().Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed);
        input.WriteIntLE(1);
        input.WriteIntLE(8);
        input.WriteIntLE(0);
        input.WriteByte(0x80);
        input.WriteZero(8);

        try
        {
            Assert.ThrowsAny<DecompressionException>(() => decoder.WriteInbound(input));
        }
        finally
        {
            decoder.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestRejectsDecompressedLengthMismatch()
    {
        EmbeddedChannel decoder = new EmbeddedChannel(new Lz4FrameDecoder(false));
        ByteBuf input = decoder.Alloc().Buffer();
        input.WriteLong(MagicNumber);
        input.WriteByte(BlockTypeCompressed);
        input.WriteIntLE(2);
        input.WriteIntLE(8);
        input.WriteIntLE(0);
        input.WriteByte(0x10);
        input.WriteByte(0);

        try
        {
            Assert.ThrowsAny<DecompressionException>(() => decoder.WriteInbound(input));
        }
        finally
        {
            decoder.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestUnexpectedBlockIdentifier()
    {
        byte[] data = (byte[])Data.Clone();
        data[1] = 0x00;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestInvalidCompressedLength()
    {
        byte[] data = (byte[])Data.Clone();
        data[12] = 0xFF;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestInvalidDecompressedLength()
    {
        byte[] data = (byte[])Data.Clone();
        data[16] = 0xFF;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestTooLargeDecompressedLength()
    {
        ByteBuf buf = Unpooled.Buffer(22, 22);
        buf.WriteLong(MagicNumber);
        buf.WriteByte(BlockTypeCompressed | 0x0F);
        buf.WriteIntLE(1);
        buf.WriteIntLE(1 << 25);
        buf.WriteIntLE(0);
        buf.WriteByte(0);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(buf));
    }

    [Fact]
    public void TestDecompressedAndCompressedLengthMismatch()
    {
        byte[] data = (byte[])Data.Clone();
        data[13] = 0x01;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestUnexpectedBlockType()
    {
        byte[] data = (byte[])Data.Clone();
        data[8] = 0x36;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestMismatchingChecksum()
    {
        byte[] data = (byte[])Data.Clone();
        data[17] = 0x01;

        ByteBuf @in = Unpooled.WrappedBuffer(data);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestChecksumErrorOfLastBlock()
    {
        byte[] data = (byte[])Data.Clone();
        data[44] = 0x01;

        Assert.ThrowsAny<DecompressionException>(() => TryDecodeAndCatchBufLeaks(channel, Unpooled.WrappedBuffer(data)));
    }

    protected override byte[] Compress(byte[] data)
    {
        // K4os supplies the raw codec. Write lz4-java's LZ4BlockOutputStream framing independently.
        using var os = new MemoryStream();
        using var writer = new BinaryWriter(os);
        int blockSize = rand.Next(MaxBlockSize + 1 - MinBlockSize) + MinBlockSize;
        int level = Math.Max(0, 32 - BitOperations.LeadingZeroCount((uint)(blockSize - 1)) - 10);
        byte[] encoded = new byte[LZ4Codec.MaximumOutputSize(Math.Min(blockSize, data.Length))];

        for (int offset = 0; offset < data.Length; offset += blockSize)
        {
            ReadOnlySpan<byte> block = data.AsSpan(offset, Math.Min(blockSize, data.Length - offset));
            int length = LZ4Codec.Encode(block, encoded);
            bool compressed = length < block.Length;

            writer.Write("LZ4Block"u8);
            writer.Write((byte)((compressed ? 0x20 : 0x10) | level));
            writer.Write(compressed ? length : block.Length);
            writer.Write(block.Length);
            writer.Write(XxHash32.HashToUInt32(block, unchecked((int)0x9747b28c)) & 0x0FFFFFFF);
            writer.Write(compressed ? encoded.AsSpan(0, length) : block);
        }

        writer.Write("LZ4Block"u8);
        writer.Write((byte)(0x10 | level));
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        return os.ToArray();
    }
}
