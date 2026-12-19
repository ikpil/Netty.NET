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

using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class LzfDecompressorTest : AbstractDecompressorTest
{
    protected override IChannelHandler CreateCompressor()
    {
        return new LzfEncoder();
    }

    protected override IDecompressor.AbstractDecompressorBuilder CreateDecompressor()
    {
        return LzfDecompressor.CreateBuilder();
    }

    [Fact]
    public void TestUnexpectedBlockIdentifier()
    {
        ByteBuf @in = Unpooled.Buffer();
        @in.WriteShort(0x1234);
        @in.WriteByte(BlockTypeNonCompressed);
        @in.WriteShort(0);

        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        Assert.ThrowsAny<DecompressionException>(() => decompressor.AddInput(@in));
    }

    [Fact]
    public void TestUnknownTypeOfChunk()
    {
        ByteBuf @in = Unpooled.Buffer();
        @in.WriteByte(ByteZ);
        @in.WriteByte(ByteV);
        @in.WriteByte(0xFF);
        @in.WriteInt(0);

        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        Assert.ThrowsAny<DecompressionException>(() => decompressor.AddInput(@in));
    }

    [Fact]
    public void TestIncompleteHeader()
    {
        ByteBuf @in = Unpooled.Buffer();
        @in.WriteByte(ByteZ);
        @in.WriteByte(ByteV);

        using IDecompressor decompressor = CreateDecompressor().Build(IByteBufAllocator.Default);
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        decompressor.AddInput(@in);
        Assert.Equal(IDecompressor.Status.NEED_INPUT, decompressor.GetStatus());
        Assert.ThrowsAny<DecompressionException>(decompressor.EndOfInput);
    }
}
