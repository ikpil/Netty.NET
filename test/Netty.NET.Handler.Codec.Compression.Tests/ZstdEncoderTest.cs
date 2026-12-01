/*
 * Copyright 2021 The Netty Project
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

using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using ZstdSharp;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class ZstdEncoderTest : AbstractEncoderTest
{
    public static IEnumerable<object[]> HugeData()
    {
        byte[] bytesHuge = new byte[36 * 1024 * 1024];
        ByteBuf heap = Unpooled.WrappedBuffer(bytesHuge);
        ByteBuf direct = Unpooled.DirectBuffer(bytesHuge.Length);
        direct.WriteBytes(bytesHuge);

        return new[] { new object[] { heap }, new object[] { direct } };
    }

    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new ZstdEncoder());
    }

    [Theory]
    [MemberData(nameof(LargeData), DisableDiscoveryEnumeration = true)]
    public void TestCompressionOfLargeBatchedFlow(ByteBuf data)
    {
        TestCompressionOfLargeDataBatchedFlow(data);
    }

    [Theory]
    [MemberData(nameof(HugeData), DisableDiscoveryEnumeration = true)]
    public void TestCompressionOfHugeBatchedFlow(ByteBuf data)
    {
        TestCompressionOfLargeDataBatchedFlow(data);
    }

    [Theory]
    [MemberData(nameof(SmallData), DisableDiscoveryEnumeration = true)]
    public void TestCompressionOfSmallBatchedFlow(ByteBuf data)
    {
        TestCompressionOfBatchedFlow(data);
    }

    private void TestCompressionOfLargeDataBatchedFlow(ByteBuf data)
    {
        const int firstLength = 65535;
        int dataLength = data.ReadableBytes();
        ByteBuf decompressed = null;

        try
        {
            Assert.True(channel.WriteOutbound(data.RetainedSlice(0, firstLength)));
            Assert.True(channel.WriteOutbound(data.RetainedSlice(firstLength, dataLength - firstLength)));
            Assert.True(channel.Finish());

            decompressed = ReadDecompressed(dataLength);
            Assert.Equal(data, decompressed);
        }
        finally
        {
            decompressed?.Release();
            data.Release();
        }
    }

    protected override ByteBuf Decompress(ByteBuf compressed, int originalLength)
    {
        using var input = new ByteBufInputStream(compressed, true);
        using var zstdStream = new DecompressionStream(input, leaveOpen: true);
        byte[] decompressed = new byte[originalLength];
        int remaining = originalLength;

        while (remaining > 0)
        {
            int read = zstdStream.Read(decompressed, originalLength - remaining, remaining);
            if (read == 0)
            {
                break;
            }

            remaining -= read;
        }

        Assert.Equal(0, remaining);
        Assert.Equal(-1, zstdStream.ReadByte());

        return Unpooled.WrappedBuffer(decompressed);
    }
}
