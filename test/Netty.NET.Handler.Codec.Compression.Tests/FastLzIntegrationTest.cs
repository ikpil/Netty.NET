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

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class FastLzIntegrationTest : AbstractIntegrationTest
{

    public class TestWithChecksum : AbstractIntegrationTest
    {

        protected override EmbeddedChannel CreateEncoder()
        {
            return new EmbeddedChannel(new FastLzFrameEncoder(true));
        }

        protected override EmbeddedChannel CreateDecoder()
        {
            return new EmbeddedChannel(new FastLzFrameDecoder(true));
        }
    }

    public class TestRandomChecksum : AbstractIntegrationTest
    {

        protected override EmbeddedChannel CreateEncoder()
        {
            return new EmbeddedChannel(new FastLzFrameEncoder(rand.Next(2) == 0));
        }

        protected override EmbeddedChannel CreateDecoder()
        {
            return new EmbeddedChannel(new FastLzFrameDecoder(rand.Next(2) == 0));
        }
    }

    protected override EmbeddedChannel CreateEncoder()
    {
        return new EmbeddedChannel(new FastLzFrameEncoder(rand.Next(2) == 0));
    }

    protected override EmbeddedChannel CreateDecoder()
    {
        return new EmbeddedChannel(new FastLzFrameDecoder(rand.Next(2) == 0));
    }

    // test batched flow of data
    protected override void TestIdentity(byte[] data, bool heapBuffer)
    {
        InitChannels();
        ByteBuf original = heapBuffer? Unpooled.WrappedBuffer(data) :
                Unpooled.DirectBuffer(data.Length).WriteBytes(data);
        CompositeByteBuf compressed = Unpooled.CompositeBuffer();
        CompositeByteBuf decompressed = Unpooled.CompositeBuffer();

        try
        {
            Random rng = new Random(rand.Next());
            int written = 0, length = rng.Next(100);
            ByteBuf @in;

            while (written + length < data.Length)
            {
                @in = Unpooled.WrappedBuffer(data, written, length);
                encoder.WriteOutbound(@in);
                written += length;
                length = rng.Next(100);
            }

            @in = Unpooled.WrappedBuffer(data, written, data.Length - written);
            encoder.WriteOutbound(@in);
            encoder.Finish();

            ByteBuf msg;

            while ((msg = encoder.ReadOutbound<ByteBuf>()) != null)
            {
                compressed.AddComponent(msg, true);
            }

            byte[] compressedArray = new byte[compressed.ReadableBytes()];
            compressed.ReadBytes(compressedArray);
            written = 0;
            length = rng.Next(100);

            while (written + length < compressedArray.Length)
            {
                @in = Unpooled.WrappedBuffer(compressedArray, written, length);
                decoder.WriteInbound(@in);
                written += length;
                length = rng.Next(100);
            }

            @in = Unpooled.WrappedBuffer(compressedArray, written, compressedArray.Length - written);
            decoder.WriteInbound(@in);

            Assert.False(compressed.IsReadable());

            while ((msg = decoder.ReadInbound<ByteBuf>()) != null)
            {
                decompressed.AddComponent(msg, true);
            }

            Assert.Equal(original, decompressed);
        }
        finally
        {
            compressed.Release();
            decompressed.Release();
            original.Release();
            CloseChannels();
        }
    }
}
