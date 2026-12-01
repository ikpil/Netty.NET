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

using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Codec.Socksx.V5;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Socks.Tests.Socksx.V5;

public class Socks5PrivateAuthRequestDecoderTest
{
    [Fact]
    public void TestAuthRequestDecoder()
    {
        byte[] token = { 1, 2, 3, 4 };
        var channel = new EmbeddedChannel(new Socks5PrivateAuthRequestDecoder());
        channel.WriteInbound(Unpooled.WrappedBuffer(new byte[] { 0x01, 0x04, 1, 2, 3, 4, (byte)'G', (byte)'E', (byte)'T' }));

        ISocks5PrivateAuthRequest request = channel.ReadInbound<ISocks5PrivateAuthRequest>();
        Assert.True(request.DecoderResult().IsSuccess());
        Assert.Equal(token, request.PrivateToken());

        ByteBuf remaining = channel.ReadInbound<ByteBuf>();
        try
        {
            Assert.Equal("GET", remaining.ToString(Encoding.ASCII));
        }
        finally
        {
            remaining.Release();
        }

        Assert.Null(channel.ReadInbound());
        Assert.False(channel.Finish());
    }

    [Fact]
    public void TestDiscardsDataAfterFailure()
    {
        var channel = new EmbeddedChannel(new Socks5PrivateAuthRequestDecoder());
        channel.WriteInbound(Unpooled.WrappedBuffer(new byte[] { 0x02, 0x03, (byte)'a', (byte)'b', (byte)'c' }));

        ISocks5PrivateAuthRequest request = channel.ReadInbound<ISocks5PrivateAuthRequest>();
        Assert.True(request.DecoderResult().IsFailure());

        // Nothing received after a failed sub-negotiation may be passed to the next handler.
        channel.WriteInbound(Unpooled.WrappedBuffer("GET"u8.ToArray()));
        object next = channel.ReadInbound();
        ReferenceCountUtil.Release(next);

        Assert.Null(next);
        Assert.False(channel.Finish());
    }
}
