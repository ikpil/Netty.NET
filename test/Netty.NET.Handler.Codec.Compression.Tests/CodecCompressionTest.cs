/*
 * Copyright 2024 The Netty Project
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

using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class CodecCompressionTest
{
    [Fact]
    public void TestBrotli()
    {
        TestCompress(new BrotliEncoder());
    }

    [Fact]
    public void TestZstd()
    {
        TestCompress(new ZstdEncoder());
    }

    private static void TestCompress(MessageToByteEncoder<ByteBuf> encoder)
    {
        var channel = new EmbeddedChannel(encoder);

        try
        {
            ByteBuf data = Unpooled.CopiedBuffer("some-string", Encoding.UTF8);
            Assert.True(channel.WriteOutbound(data));
            Assert.True(channel.Finish());
            Assert.Equal(0, data.ReadableBytes());

            int size = 0;
            for (ByteBuf chunk = channel.ReadOutbound<ByteBuf>(); chunk != null; chunk = channel.ReadOutbound<ByteBuf>())
            {
                // Zstd can emit an empty buffer on flush.
                if (!ReferenceEquals(chunk, Unpooled.EmptyBuffer))
                {
                    size += chunk.ReadableBytes();
                    Assert.True(chunk.Release());
                }
            }

            Assert.True(size > 0);
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }
}
