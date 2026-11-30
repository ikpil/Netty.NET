/*
 * Copyright 2020 The Netty Project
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
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Codec.Quic;
using Netty.NET.Transport.Channels;
using Assert = XunitAssertMessages.AssertM;

namespace Netty.NET.Handler.Codec.Http3.Tests;

public abstract class AbstractHttp3FrameTypeValidationHandlerTest<T> : IDisposable where T : class, IHttp3Frame
{

    private readonly QuicStreamType defaultStreamType;
    private readonly bool isOutbound;
    private readonly bool isInbound;
    private protected EmbeddedQuicChannel parent;
    private protected QpackAttributes qpackAttributes;

    protected abstract IChannelHandler NewHandler(bool server);

    protected abstract List<T> NewValidFrames();

    protected abstract List<IHttp3Frame> NewInvalidFrames();

    protected AbstractHttp3FrameTypeValidationHandlerTest(QuicStreamType defaultStreamType,
                                                          bool isInbound, bool isOutbound)
    {
        this.defaultStreamType = defaultStreamType;
        this.isInbound = isInbound;
        this.isOutbound = isOutbound;
    }

    public static TheoryData<bool> Data()
    {
        return new TheoryData<bool> { true, false };
    }

    protected virtual void SetUp(bool server)
    {
        parent = new EmbeddedQuicChannel(server);
        qpackAttributes = new QpackAttributes(parent, false);
        Http3.SetQpackAttributes(parent, qpackAttributes);
    }

    public void Dispose()
    {
        if (parent != null)
        {
            QpackAttributes qpackAttributes = Http3.GetQpackAttributes(parent);
            Assert.NotNull(qpackAttributes);

            if (qpackAttributes.DecoderStreamAvailable())
            {
                Assert.False(((EmbeddedQuicStreamChannel) qpackAttributes.DecoderStream()).Finish());
            }

            if (qpackAttributes.EncoderStreamAvailable())
            {
                Assert.False(((EmbeddedQuicStreamChannel) qpackAttributes.EncoderStream()).Finish());
            }

            Assert.False(parent.Finish());
        }
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestValidTypeInbound(bool server)
    {
        Assert.SkipUnless(isInbound, "isInbound");
        SetUp(server);
        EmbeddedQuicStreamChannel channel = NewStream(defaultStreamType, NewHandler(server));
        List<T> validFrames = NewValidFrames();

        foreach (T valid in validFrames)
        {
            Assert.True(channel.WriteInbound(valid));
            T read = channel.ReadInbound<T>();
            Http3TestUtils.AssertFrameSame(valid, read);

            if (valid is IHttp3SettingsFrame)
            {
                AfterSettingsFrameRead((IHttp3SettingsFrame) valid);
            }
        }

        Assert.False(channel.Finish());
    }

    protected virtual void AfterSettingsFrameRead(IHttp3SettingsFrame settingsFrame)
    {
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestValidTypeOutbound(bool server)
    {
        Assert.SkipUnless(isOutbound, "isOutbound");
        SetUp(server);
        EmbeddedQuicStreamChannel channel = NewStream(defaultStreamType, NewHandler(server));
        List<T> validFrames = NewValidFrames();

        foreach (T valid in validFrames)
        {
            Assert.True(channel.WriteOutbound(valid));
            T read = channel.ReadOutbound<T>();
            Http3TestUtils.AssertFrameSame(valid, read);
        }

        Assert.False(channel.Finish());
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestInvalidTypeInbound(bool server)
    {
        Assert.SkipUnless(isInbound, "isInbound");
        SetUp(server);
        EmbeddedQuicStreamChannel channel = NewStream(defaultStreamType, NewHandler(server));

        Http3ErrorCode errorCode = InboundErrorCodeInvalid();
        List<IHttp3Frame> invalidFrames = NewInvalidFrames();

        foreach (IHttp3Frame invalid in invalidFrames)
        {
            Exception e = Assert.ThrowsAny<Exception>(() => channel.WriteInbound(invalid));
            Http3TestUtils.AssertException(errorCode, e);

            Http3TestUtils.AssertFrameReleased(invalid);
        }

        Http3TestUtils.VerifyClose(invalidFrames.Count, errorCode, parent);
        Assert.False(channel.Finish());
    }

    protected virtual Http3ErrorCode InboundErrorCodeInvalid()
    {
        return Http3ErrorCode.H3_FRAME_UNEXPECTED;
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestInvalidTypeOutbound(bool server)
    {
        Assert.SkipUnless(isOutbound, "isOutbound");
        SetUp(server);
        EmbeddedQuicStreamChannel channel = NewStream(defaultStreamType, NewHandler(server));

        List<IHttp3Frame> invalidFrames = NewInvalidFrames();

        foreach (IHttp3Frame invalid in invalidFrames)
        {
            Exception e = Assert.ThrowsAny<Exception>(() => channel.WriteOutbound(invalid));
            Http3TestUtils.AssertException(Http3ErrorCode.H3_FRAME_UNEXPECTED, e);

            Http3TestUtils.AssertFrameReleased(invalid);
        }

        Assert.False(channel.Finish());
    }

    private protected EmbeddedQuicStreamChannel QPACKEncoderStream()
    {
        Assert.True(qpackAttributes.EncoderStreamAvailable());
        return (EmbeddedQuicStreamChannel) qpackAttributes.EncoderStream();
    }

    private protected EmbeddedQuicStreamChannel QPACKDecoderStream()
    {
        Assert.True(qpackAttributes.DecoderStreamAvailable());
        return (EmbeddedQuicStreamChannel) qpackAttributes.DecoderStream();
    }

    private protected void ReadAndReleaseStreamHeader(EmbeddedQuicStreamChannel stream)
    {
        ByteBuf streamType = stream.ReadOutbound<ByteBuf>();
        Assert.Equal(streamType.ReadableBytes(), 1);
        ReferenceCountUtil.Release(streamType);
    }

    private protected virtual EmbeddedQuicStreamChannel NewStream(QuicStreamType streamType, IChannelHandler handler)
    {
        return (EmbeddedQuicStreamChannel) parent.CreateStreamAsync(streamType, handler).GetAwaiter().GetResult();
    }
}
