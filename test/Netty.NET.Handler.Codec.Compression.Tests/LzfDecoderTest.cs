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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class LzfDecoderTest : AbstractDecoderTest
{
    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new LzfDecoder());
    }

    [Fact]
    public void TestUnexpectedBlockIdentifier()
    {
        ByteBuf @in = Unpooled.Buffer();
        @in.WriteShort(0x1234);
        @in.WriteByte(BlockTypeNonCompressed);
        @in.WriteShort(0);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    [Fact]
    public void TestUnknownTypeOfChunk()
    {
        ByteBuf @in = Unpooled.Buffer();
        @in.WriteByte(ByteZ);
        @in.WriteByte(ByteV);
        @in.WriteByte(0xFF);
        @in.WriteInt(0);

        Assert.ThrowsAny<DecompressionException>(() => channel.WriteInbound(@in));
    }

    protected override byte[] Compress(byte[] data)
    {
        using var encoder = new ChunkEncoder();
        byte[] output = new byte[EstimateMaxWorkspaceSize(data.Length) + 1];
        int written = 0;

        for (int i = 0; i < data.Length; i += MaxChunkLen)
        {
            int length = Math.Min(MaxChunkLen, data.Length - i);
            written += encoder.AppendEncodedChunk(data.AsSpan(i, length), i, output.AsSpan(written));
        }

        return output[..written];
    }
}
