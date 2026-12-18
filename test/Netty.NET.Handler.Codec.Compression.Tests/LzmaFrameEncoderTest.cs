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

using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using SevenZip.Compression.LZMA;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class LzmaFrameEncoderTest : AbstractEncoderTest
{
    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new LzmaFrameEncoder());
    }

    // xUnit inherits the base MemberData attribute even when a method is overridden.
    public new static IEnumerable<object[]> BatchedData()
    {
        return SmallData();
    }

    public override void TestCompressionOfBatchedFlowOfData(ByteBuf data)
    {
        TestCompressionOfBatchedFlow(data);
    }

    protected override void TestCompressionOfBatchedFlow(ByteBuf data)
    {
        List<int> originalLengths = new List<int>();
        int dataLength = data.ReadableBytes();
        int written = 0, length = rand.Next(50);
        ByteBuf @in;

        while (written + length < dataLength)
        {
            @in = data.RetainedSlice(written, length);
            Assert.True(channel.WriteOutbound(@in));
            written += length;
            originalLengths.Add(length);
            length = rand.Next(50);
        }

        length = dataLength - written;
        @in = data.RetainedSlice(written, dataLength - written);
        originalLengths.Add(length);
        Assert.True(channel.WriteOutbound(@in));
        Assert.True(channel.Finish());

        CompositeByteBuf decompressed = Unpooled.CompositeBuffer();
        ByteBuf msg;
        int i = 0;

        while ((msg = channel.ReadOutbound<ByteBuf>()) != null)
        {
            ByteBuf decompressedMsg = Decompress(msg, originalLengths[i++]);
            decompressed.AddComponent(decompressedMsg, increaseWriterIndex: true);
        }

        Assert.Equal(originalLengths.Count, i);
        Assert.Equal(data, decompressed);

        decompressed.Release();
        data.Release();
    }

    protected override ByteBuf Decompress(ByteBuf compressed, int originalLength)
    {
        byte[] decompressed = new byte[originalLength];
        using var input = new ByteBufInputStream(compressed, true);
        using var lzmaIs = new MemoryStream();

        // Read the LZMA header as LzmaInputStream does, independently of the expected length.
        byte[] properties = new byte[5];
        input.ReadExactly(properties);
        Decoder decoder = new Decoder();
        decoder.SetDecoderProperties(properties);
        long outSize = BinaryPrimitives.ReverseEndianness(input.ReadInt64());
        decoder.Code(input, lzmaIs, input.Available(), outSize, null);
        lzmaIs.Position = 0;

        int remaining = originalLength;

        while (remaining > 0)
        {
            int read = lzmaIs.Read(decompressed, originalLength - remaining, remaining);

            if (read > 0)
            {
                remaining -= read;
            }
            else
            {
                break;
            }
        }

        Assert.Equal(-1, lzmaIs.ReadByte());

        return Unpooled.WrappedBuffer(decompressed);
    }
}
