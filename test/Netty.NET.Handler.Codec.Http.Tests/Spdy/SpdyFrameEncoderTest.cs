/*
 * Copyright 2026 The Netty Project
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
using Netty.NET.Handler.Codec.Spdy;
using static Netty.NET.Handler.Codec.Spdy.SpdyCodecUtil;

namespace Netty.NET.Handler.Codec.Http.Tests.Spdy;

public class SpdyFrameEncoderTest
{
    [Fact]
    public void TestDataFrameWithMaximumLength()
    {
        var encoder = new SpdyFrameEncoder(SpdyVersion.SPDY_3_1);
        IByteBufAllocator allocator = UnpooledByteBufAllocator.Default;
        ByteBuf data = allocator.Buffer(SPDY_MAX_LENGTH).WriteZero(SPDY_MAX_LENGTH);
        ByteBuf frame = null;

        try
        {
            data.SetByte(0, 0x41);
            data.SetByte(SPDY_MAX_LENGTH - 1, 0x42);
            frame = encoder.EncodeDataFrame(allocator, 1, false, data);

            Assert.Equal(SPDY_MAX_LENGTH, frame.GetUnsignedMedium(5));
            Assert.Equal(SPDY_HEADER_SIZE + SPDY_MAX_LENGTH, frame.ReadableBytes());
            Assert.Equal(data, frame.Slice(SPDY_HEADER_SIZE, SPDY_MAX_LENGTH));
        }
        finally
        {
            frame?.Release();
            data.Release();
        }
    }

    [Fact]
    public void TestDataFrameLongerThanTheLengthFieldIsRejected()
    {
        var encoder = new SpdyFrameEncoder(SpdyVersion.SPDY_3_1);
        IByteBufAllocator allocator = UnpooledByteBufAllocator.Default;

        // A 2^24 byte body would be written with the length 0.
        ByteBuf data = allocator.Buffer(SPDY_MAX_LENGTH + 1).WriterIndex(SPDY_MAX_LENGTH + 1);
        try
        {
            Assert.Throws<ArgumentException>(() => encoder.EncodeDataFrame(allocator, 1, false, data));
        }
        finally
        {
            data.Release();
        }
    }

    [Fact]
    public void TestHeaderBlockLongerThanTheLengthFieldIsRejected()
    {
        var encoder = new SpdyFrameEncoder(SpdyVersion.SPDY_3_1);
        IByteBufAllocator allocator = UnpooledByteBufAllocator.Default;

        // SYN_REPLY and HEADERS add 4 bytes for the stream id, SYN_STREAM 10.
        ByteBuf headerBlock = allocator.Buffer(SPDY_MAX_LENGTH - 3).WriterIndex(SPDY_MAX_LENGTH - 3);
        try
        {
            Assert.Throws<ArgumentException>(() => encoder.EncodeSynReplyFrame(allocator, 1, false, headerBlock));
            Assert.Throws<ArgumentException>(() => encoder.EncodeHeadersFrame(allocator, 1, false, headerBlock));
            Assert.Throws<ArgumentException>(
                () => encoder.EncodeSynStreamFrame(allocator, 1, 0, 0, false, false, headerBlock));
        }
        finally
        {
            headerBlock.Release();
        }
    }
}
