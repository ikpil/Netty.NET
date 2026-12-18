/*
 * Copyright 2018 The Netty Project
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
using Netty.NET.Handler.Codec.Sctp;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Sctp;

namespace Netty.NET.Handler.Codec.Tests.Sctp;

public class SctpMessageCompletionHandlerTest
{
    [Fact]
    public void TestFragmentsReleased()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler());
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer2 = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        SctpMessage message = new SctpMessage(new TestMessageInfo(false, 1), buffer);

        Assert.False(channel.WriteInbound(message));
        Assert.Equal(1, buffer.RefCnt());

        SctpMessage message2 = new SctpMessage(new TestMessageInfo(false, 2), buffer2);

        Assert.False(channel.WriteInbound(message2));
        Assert.Equal(1, buffer2.RefCnt());

        Assert.False(channel.Finish());
        Assert.Equal(0, buffer.RefCnt());
        Assert.Equal(0, buffer2.RefCnt());
    }

    [Fact]
    public void TestIncompleteMessagesLimited()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler(1, 2));
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer2 = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        SctpMessage message = new SctpMessage(new TestMessageInfo(false, 1), buffer);

        Assert.False(channel.WriteInbound(message));
        Assert.Equal(1, buffer.RefCnt());

        SctpMessage message2 = new SctpMessage(new TestMessageInfo(false, 2), buffer2);
        Assert.ThrowsAny<CodecException>(() => channel.WriteInbound(message2));

        // exceptionCaught closes the channel, triggering handlerRemoved which releases all buffered fragments
        Assert.Equal(0, buffer.RefCnt());
        Assert.Equal(0, buffer2.RefCnt());

        Assert.False(channel.Finish());
    }

    [Fact]
    public void TestFragmentsLimited()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler(1, 2));
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer2 = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer3 = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 1), buffer)));
        Assert.Equal(1, buffer.RefCnt());

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 1), buffer2)));
        Assert.Equal(1, buffer2.RefCnt());

        Assert.ThrowsAny<CodecException>(() =>
            channel.WriteInbound(new SctpMessage(new TestMessageInfo(true, 1), buffer3)));
        Assert.Equal(0, buffer3.RefCnt());

        Assert.False(channel.Finish());
        Assert.Equal(0, buffer.RefCnt());
        Assert.Equal(0, buffer2.RefCnt());
    }

    [Fact]
    public void TestBufferedBytesLimited()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler(2, 2, 8));
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer2 = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer3 = Unpooled.WrappedBuffer(new byte[] { 1 });

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 1), buffer)));
        Assert.Equal(1, buffer.RefCnt());

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 2), buffer2)));
        Assert.Equal(1, buffer2.RefCnt());

        Assert.ThrowsAny<CodecException>(() =>
            channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 1), buffer3)));
        Assert.Equal(0, buffer.RefCnt());
        Assert.Equal(0, buffer2.RefCnt());
        Assert.Equal(0, buffer3.RefCnt());

        Assert.False(channel.Finish());
    }

    [Fact]
    public void TestBufferedBytesReleasedAfterCompletion()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler(2, 2, 8));
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        ByteBuf buffer2 = Unpooled.WrappedBuffer(new byte[] { 5, 6, 7, 8 });
        ByteBuf buffer3 = Unpooled.WrappedBuffer(new byte[] { 9, 10, 11, 12, 13, 14, 15, 16 });

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 1), buffer)));

        Assert.True(channel.WriteInbound(new SctpMessage(new TestMessageInfo(true, 1), buffer2)));

        SctpMessage read = channel.ReadInbound<SctpMessage>();
        Assert.Equal(8, read.Content().ReadableBytes());
        read.Release();

        Assert.False(channel.WriteInbound(new SctpMessage(new TestMessageInfo(false, 2), buffer3)));
        Assert.Equal(1, buffer3.RefCnt());

        Assert.False(channel.Finish());
        Assert.Equal(0, buffer3.RefCnt());
    }

    [Fact]
    public void TestBufferedBytesLimitMustBePositive()
    {
        Assert.ThrowsAny<ArgumentException>(() => new SctpMessageCompletionHandler(1, 1, 0));
    }

    [Fact]
    public void TestNotFragmented()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new SctpMessageCompletionHandler());
        ByteBuf buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4 });
        SctpMessage message = new SctpMessage(new TestMessageInfo(true, 1), buffer);

        Assert.True(channel.WriteInbound(message));

        SctpMessage read = channel.ReadInbound<SctpMessage>();
        Assert.Same(message, read);
        Assert.Equal(1, read.RefCnt());
        read.Release();

        Assert.False(channel.Finish());
    }

    private sealed class TestMessageInfo : IMessageInfo
    {
        private readonly bool _complete;
        private readonly int _streamNumber;

        public TestMessageInfo(bool complete, int streamNumber)
        {
            _complete = complete;
            _streamNumber = streamNumber;
        }

        public bool IsComplete()
        {
            return _complete;
        }

        public bool IsUnordered()
        {
            return false;
        }

        public int PayloadProtocolID()
        {
            return 0;
        }

        public int StreamNumber()
        {
            return _streamNumber;
        }
    }
}
