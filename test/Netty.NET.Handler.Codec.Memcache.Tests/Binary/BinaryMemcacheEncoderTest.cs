/*
 * Copyright 2013 The Netty Project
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
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec;
using Netty.NET.Handler.Codec.Memcache;
using Netty.NET.Handler.Codec.Memcache.Binary;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Memcache.Tests.Binary;

/**
 * Verifies the correct functionality of the {@link AbstractBinaryMemcacheEncoder}.
 */
public class BinaryMemcacheEncoderTest : IDisposable
{

    public const int DEFAULT_HEADER_SIZE = 24;

    private EmbeddedChannel channel;

    public BinaryMemcacheEncoderTest()
    {
        Setup();
    }

    public void Dispose()
    {
        Teardown();
    }

    private void Setup()
    {
        channel = new EmbeddedChannel(new BinaryMemcacheRequestEncoder());
    }

    private void Teardown()
    {
        channel.FinishAndReleaseAll();
    }

    [Fact]
    public void ShouldEncodeDefaultHeader()
    {
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();

        bool result = channel.WriteOutbound(request);
        Assert.True(result);
        Assert.True(channel.Finish());

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(DEFAULT_HEADER_SIZE, written.ReadableBytes());
        Assert.Equal((byte) 0x80, written.ReadByte());
        Assert.Equal((byte) 0x00, written.ReadByte());
        written.Release();
    }

    [Fact]
    public void ShouldEncodeCustomHeader()
    {
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();
        request.SetMagic((byte) 0xAA);
        request.SetOpcode(BinaryMemcacheOpcodes.GET);

        bool result = channel.WriteOutbound(request);
        Assert.True(result);

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(DEFAULT_HEADER_SIZE, written.ReadableBytes());
        Assert.Equal((byte) 0xAA, written.ReadByte());
        Assert.Equal(BinaryMemcacheOpcodes.GET, written.ReadByte());
        written.Release();
    }

    [Fact]
    public void ShouldEncodeExtras()
    {
        string extrasContent = "netty<3memcache";
        ByteBuf extras = Unpooled.CopiedBuffer(extrasContent, Encoding.UTF8);
        int extrasLength = extras.ReadableBytes();

        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest(Unpooled.EmptyBuffer, extras);

        bool result = channel.WriteOutbound(request);
        Assert.True(result);

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(DEFAULT_HEADER_SIZE + extrasLength, written.ReadableBytes());
        written.SkipBytes(DEFAULT_HEADER_SIZE);
        Assert.Equal(extrasContent, written.ReadSlice(extrasLength).ToString(Encoding.UTF8));
        written.Release();
    }

    [Fact]
    public void ShouldEncodeKey()
    {
        ByteBuf key = Unpooled.CopiedBuffer("netty", Encoding.UTF8);
        int keyLength = key.ReadableBytes();

        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest(key);

        bool result = channel.WriteOutbound(request);
        Assert.True(result);

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(DEFAULT_HEADER_SIZE + keyLength, written.ReadableBytes());
        written.SkipBytes(DEFAULT_HEADER_SIZE);
        Assert.Equal("netty", written.ReadSlice(keyLength).ToString(Encoding.UTF8));
        written.Release();
    }

    [Fact]
    public void ShouldEncodeContent()
    {
        DefaultMemcacheContent content1 =
            new DefaultMemcacheContent(Unpooled.CopiedBuffer("Netty", Encoding.UTF8));
        DefaultLastMemcacheContent content2 =
            new DefaultLastMemcacheContent(Unpooled.CopiedBuffer(" Rocks!", Encoding.UTF8));
        int totalBodyLength = content1.Content().ReadableBytes() + content2.Content().ReadableBytes();

        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();
        request.SetTotalBodyLength(totalBodyLength);

        bool result = channel.WriteOutbound(request);
        Assert.True(result);
        result = channel.WriteOutbound(content1);
        Assert.True(result);
        result = channel.WriteOutbound(content2);
        Assert.True(result);

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(DEFAULT_HEADER_SIZE, written.ReadableBytes());
        written.Release();

        written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(content1.Content().ReadableBytes(), written.ReadableBytes());
        Assert.Equal("Netty",
                written.ReadSlice(content1.Content().ReadableBytes()).ToString(Encoding.UTF8)
        );
        written.Release();

        written = channel.ReadOutbound<ByteBuf>();
        Assert.Equal(content2.Content().ReadableBytes(), written.ReadableBytes());
        Assert.Equal(" Rocks!",
                written.ReadSlice(content2.Content().ReadableBytes()).ToString(Encoding.UTF8)
        );
        written.Release();
    }

    [Fact]
    public void ShouldFailWithoutLastContent()
    {
        channel.WriteOutbound(new DefaultMemcacheContent(Unpooled.EmptyBuffer));
        Assert.Throws<EncoderException>(() => channel.WriteOutbound(new DefaultBinaryMemcacheRequest()));
    }

    [Fact]
    public void ShouldEncodeExtrasLongerThan127Bytes()
    {
        ByteBuf key = Unpooled.CopiedBuffer("netty", Encoding.UTF8);
        ByteBuf extras = Unpooled.Buffer().WriteZero(200);
        ByteBuf content = Unpooled.CopiedBuffer("memcache", Encoding.UTF8);
        IFullBinaryMemcacheRequest request = new DefaultFullBinaryMemcacheRequest(key, extras, content);
        Assert.Equal(200 + 5 + 8, request.TotalBodyLength());
        Assert.True(channel.WriteOutbound(request));

        ByteBuf written = Unpooled.Buffer();
        try
        {
            while (channel.ReadOutbound<ByteBuf>() is { } chunk)
            {
                try
                {
                    written.WriteBytes(chunk);
                }
                finally
                {
                    chunk.Release();
                }
            }

            Assert.Equal(DEFAULT_HEADER_SIZE + 200 + 5 + 8, written.ReadableBytes());
            Assert.Equal((byte)200, written.GetByte(4));
            AssertDecodedRequest(written, decoded =>
            {
                Assert.Equal(200, decoded.Extras().ReadableBytes());
                Assert.Equal("netty", decoded.Key().ToString(Encoding.UTF8));
                Assert.Equal("memcache", decoded.Content().ToString(Encoding.UTF8));
            });
        }
        finally
        {
            written.Release();
        }
    }

    [Fact]
    public void ShouldRejectKeyLongerThan65535Bytes()
    {
        ByteBuf key = Unpooled.Buffer().WriteZero(65536);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = new DefaultBinaryMemcacheRequest(key);
            });
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                request.SetKey(key);
            });
            Assert.Equal((short)0, request.KeyLength());
            Assert.Equal(0, request.TotalBodyLength());
        }
        finally
        {
            key.Release();
            request.Release();
        }
    }

    [Fact]
    public void ShouldRejectExtrasLongerThan255Bytes()
    {
        ByteBuf extras = Unpooled.Buffer().WriteZero(256);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = new DefaultBinaryMemcacheRequest(Unpooled.EmptyBuffer, extras);
            });
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                request.SetExtras(extras);
            });
            Assert.Equal((byte)0, request.ExtrasLength());
            Assert.Equal(0, request.TotalBodyLength());
        }
        finally
        {
            extras.Release();
            request.Release();
        }
    }

    [Fact]
    public void ShouldRejectKeyModifiedAfterSetKey()
    {
        ByteBuf key = Unpooled.CopiedBuffer("k", Encoding.UTF8);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();
        request.SetKey(key);
        key.WriteZero(DEFAULT_HEADER_SIZE);

        Assert.Throws<EncoderException>(() => channel.WriteOutbound(request));
        Assert.Equal(0, key.RefCnt());
        Assert.Equal(0, request.RefCnt());
        Assert.Null(channel.ReadOutbound());
    }

    [Fact]
    public void ShouldRejectExtrasModifiedAfterSetExtras()
    {
        ByteBuf extras = Unpooled.Buffer().WriteZero(8);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest();
        request.SetExtras(extras);
        extras.WriteZero(4);

        Assert.Throws<EncoderException>(() =>
        {
            channel.WriteOutbound(request);
        });
        Assert.Equal(0, extras.RefCnt());
        Assert.Equal(0, request.RefCnt());
        Assert.Null(channel.ReadOutbound());
    }

    [Fact]
    public void ShouldKeepOldKeyAndExtrasWhenRejectingOversizedReplacement()
    {
        ByteBuf key = Unpooled.CopiedBuffer("netty", Encoding.UTF8);
        ByteBuf extras = Unpooled.Buffer().WriteZero(8);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest(key, extras);
        ByteBuf oversizedKey = Unpooled.Buffer().WriteZero(65536);
        ByteBuf oversizedExtras = Unpooled.Buffer().WriteZero(256);

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                request.SetKey(oversizedKey);
            });
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                request.SetExtras(oversizedExtras);
            });

            Assert.Equal(1, key.RefCnt());
            Assert.Equal(1, extras.RefCnt());
            Assert.Same(key, request.Key());
            Assert.Same(extras, request.Extras());
            Assert.Equal((short)5, request.KeyLength());
            Assert.Equal((byte)8, request.ExtrasLength());
            Assert.Equal(13, request.TotalBodyLength());
        }
        finally
        {
            oversizedKey.Release();
            oversizedExtras.Release();
            request.Release();
        }
    }

    [Fact]
    public void ShouldEncodeMaximumKeyAndExtrasLengths()
    {
        ByteBuf key = Unpooled.Buffer().WriteZero(65535);
        ByteBuf extras = Unpooled.Buffer().WriteZero(255);
        IBinaryMemcacheRequest request = new DefaultBinaryMemcacheRequest(key, extras);
        Assert.Equal(65535 + 255, request.TotalBodyLength());
        Assert.True(channel.WriteOutbound(request));

        ByteBuf written = channel.ReadOutbound<ByteBuf>();
        try
        {
            Assert.Equal(DEFAULT_HEADER_SIZE + 65535 + 255, written.ReadableBytes());
            Assert.Equal(65535, written.GetUnsignedShort(2));
            Assert.Equal((byte)255, written.GetByte(4));
            AssertDecodedRequest(written, decoded =>
            {
                Assert.Equal(65535, decoded.Key().ReadableBytes());
                Assert.Equal(255, decoded.Extras().ReadableBytes());
                Assert.Equal(0, decoded.Content().ReadableBytes());
            });
        }
        finally
        {
            written.Release();
        }
    }

    [Fact]
    public void ShouldRejectOversizedKeyAndExtrasInFullResponse()
    {
        ByteBuf key = Unpooled.Buffer().WriteZero(65536);
        ByteBuf extras = Unpooled.Buffer().WriteZero(256);

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = new DefaultFullBinaryMemcacheResponse(key, Unpooled.EmptyBuffer);
            });
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                _ = new DefaultFullBinaryMemcacheResponse(Unpooled.EmptyBuffer, extras);
            });
        }
        finally
        {
            key.Release();
            extras.Release();
        }
    }

    [Fact]
    public void ShouldReleaseContentOfRejectedFullRequest()
    {
        ByteBuf key = Unpooled.CopiedBuffer("k", Encoding.UTF8);
        ByteBuf content = Unpooled.CopiedBuffer("memcache", Encoding.UTF8);
        IFullBinaryMemcacheRequest request = new DefaultFullBinaryMemcacheRequest(key, null, content);
        key.WriteZero(4);

        Assert.Throws<EncoderException>(() =>
        {
            channel.WriteOutbound(request);
        });
        Assert.Equal(0, key.RefCnt());
        Assert.Equal(0, content.RefCnt());
        Assert.Equal(0, request.RefCnt());
        Assert.Null(channel.ReadOutbound());
    }

    private static void AssertDecodedRequest(ByteBuf written, Action<IFullBinaryMemcacheRequest> assertions)
    {
        var decoder = new EmbeddedChannel(
            new BinaryMemcacheRequestDecoder(), new BinaryMemcacheObjectAggregator(int.MaxValue));

        try
        {
            Assert.True(decoder.WriteInbound(written.Retain()));
            IFullBinaryMemcacheRequest decoded = decoder.ReadInbound<IFullBinaryMemcacheRequest>();
            try
            {
                assertions(decoded);
            }
            finally
            {
                decoded.Release();
            }

            Assert.Null(decoder.ReadInbound());
            Assert.False(decoder.Finish());
        }
        finally
        {
            decoder.FinishAndReleaseAll();
        }
    }
}
