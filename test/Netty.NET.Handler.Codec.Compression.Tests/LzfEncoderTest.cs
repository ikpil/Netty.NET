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
using System.Buffers.Binary;
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class LzfEncoderTest : AbstractEncoderTest
{
    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new LzfEncoder());
    }

    protected override ByteBuf Decompress(ByteBuf compressed, int originalLength)
    {
        byte[] compressedArray = new byte[compressed.ReadableBytes()];
        compressed.ReadBytes(compressedArray);
        compressed.Release();

        using var output = new MemoryStream();
        ReadOnlySpan<byte> input = compressedArray;

        while (!input.IsEmpty)
        {
            Assert.True(input.StartsWith("ZV"u8));
            int type = input[2];
            int length = BinaryPrimitives.ReadUInt16BigEndian(input[3..]);
            input = input[5..];

            if (type == BlockTypeNonCompressed)
            {
                output.Write(input[..length]);
            }
            else
            {
                Assert.Equal(BlockTypeCompressed, type);
                byte[] block = new byte[BinaryPrimitives.ReadUInt16BigEndian(input)];
                input = input[2..];
                DecodeChunk(input[..length], block, true);
                output.Write(block);
            }

            input = input[length..];
        }

        return Unpooled.WrappedBuffer(output.ToArray());
    }
}
