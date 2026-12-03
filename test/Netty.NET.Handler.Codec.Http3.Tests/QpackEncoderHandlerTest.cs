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
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Codec.Quic;
using Assert = XunitAssertMessages.AssertM;

namespace Netty.NET.Handler.Codec.Http3.Tests;

public class QpackEncoderHandlerTest : IDisposable
{

    private EmbeddedQuicChannel parent;
    private EmbeddedQuicStreamChannel encoderStream;
    private EmbeddedQuicStreamChannel decoderStream;
    private QpackDecoderDynamicTable dynamicTable;

    public void Dispose()
    {
        Assert.False(parent.FinishAndReleaseAll());
    }

    // A peer must never be able to make us buffer more than maxTableCapacity bytes for a single string literal
    // as no such literal could ever be inserted into the dynamic table anyway.
    [Fact]
    public void InsertWithLiteralNameRejectsNameLengthExceedingMaxTableCapacity()
    {
        Setup(64);

        // Declare a name length that is way larger than what could ever fit into the dynamic table, and only
        // trickle a few bytes of the (bogus) payload. Prior to the fix this would be buffered indefinitely by the
        // ByteToMessageDecoder cumulator, potentially growing towards ~2 GiB.
        ByteBuf buf = encoderStream.Alloc().Buffer();
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0100_0000, 5, int.MaxValue - 1);
        buf.WriteByte('a');

        Http3Exception e = Assert.ThrowsAny<Http3Exception>(() => encoderStream.WriteInbound(buf));
        Assert.Equal(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, e.ErrorCode());
        Assert.IsAssignableFrom<QpackException>(e.InnerException);

        Http3TestUtils.VerifyClose(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, parent);
        Assert.Equal(0, dynamicTable.InsertCount());

        FinishStreams(false);
    }

    [Fact]
    public void InsertWithNameReferenceRejectsValueLengthExceedingMaxTableCapacity()
    {
        Setup(64);

        ByteBuf buf = encoderStream.Alloc().Buffer();
        // T = 1 (static table reference), Name Index = 0.
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b1100_0000, 6, 0);
        // Declare a huge value length but never actually send that many bytes.
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0000_0000, 7, int.MaxValue - 1);
        buf.WriteByte('a');

        Http3Exception e = Assert.ThrowsAny<Http3Exception>(() => encoderStream.WriteInbound(buf));
        Assert.Equal(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, e.ErrorCode());
        Assert.IsAssignableFrom<QpackException>(e.InnerException);

        Http3TestUtils.VerifyClose(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, parent);
        Assert.Equal(0, dynamicTable.InsertCount());

        FinishStreams(false);
    }

    [Fact]
    public void InsertWithLiteralNameWithinMaxTableCapacityIsAccepted()
    {
        Setup(64);

        SetDynamicTableCapacity(64);
        Assert.False(encoderStream.WriteInbound(EncodeInsertWithLiteralName("foo", "bar")));

        Assert.Equal(1, dynamicTable.InsertCount());
        Assert.Equal((long) ("foo".Length + "bar".Length + 32), dynamicTable.Size());

        FinishStreams(true);
    }

    [Fact]
    public void InsertWithLiteralNameRejectsNameLengthOneByteOverMaxTableCapacity()
    {
        Setup(64);

        // Declare a name length that is just one byte larger than maxTableCapacity, and don't send any payload
        // bytes at all: rejection must be based purely on the declared length, before waiting for (or buffering)
        // any of the string data.
        ByteBuf buf = encoderStream.Alloc().Buffer();
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0100_0000, 5, 65);

        Http3Exception e = Assert.ThrowsAny<Http3Exception>(() => encoderStream.WriteInbound(buf));
        Assert.Equal(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, e.ErrorCode());

        Http3TestUtils.VerifyClose(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, parent);
        Assert.Equal(0, dynamicTable.InsertCount());

        FinishStreams(false);
    }

    [Fact]
    public void InsertWithLiteralNameDecodesHuffmanNameOnlyOnceWhenValueIsFragmented()
    {
        var decoder = new CountingHuffmanDecoder();
        Setup(4096, decoder);
        SetDynamicTableCapacity(4096);

        const string name = "x-cache-key";
        const string value = "warm-cache-entry";
        ByteBuf instruction = encoderStream.Alloc().Buffer();
        ByteBuf encodedName = encoderStream.Alloc().Buffer();
        try
        {
            new QpackHuffmanEncoder().Encode(encodedName, new AsciiString(name));
            QpackUtil.EncodePrefixedInteger(instruction, 0b0110_0000, 5, encodedName.ReadableBytes());
            instruction.WriteBytes(encodedName);
            QpackUtil.EncodePrefixedInteger(instruction, 0, 7, value.Length);
            instruction.WriteCharSequence(value, Encoding.ASCII);

            int length = instruction.ReadableBytes();
            for (int i = 0; i < length; i++)
            {
                Assert.False(encoderStream.WriteInbound(instruction.ReadRetainedSlice(1)));
                if (i < length - 1)
                {
                    Assert.Equal(0, dynamicTable.InsertCount());
                }
            }

            Assert.Equal(1, dynamicTable.InsertCount());
            Assert.Equal((long) (name.Length + value.Length + QpackHeaderField.ENTRY_OVERHEAD), dynamicTable.Size());
            Assert.Equal(1, decoder.DecodeCount);
            FinishStreams(true);
        }
        finally
        {
            encodedName.Release();
            instruction.Release();
        }
    }

    [Fact]
    public void InsertWithLiteralNameRejectsValueLengthExceedingMaxTableCapacityAfterName()
    {
        Setup(64);
        SetDynamicTableCapacity(64);

        ByteBuf instruction = encoderStream.Alloc().Buffer();
        QpackUtil.EncodePrefixedInteger(instruction, 0b0100_0000, 5, 3);
        instruction.WriteCharSequence("foo", Encoding.ASCII);
        QpackUtil.EncodePrefixedInteger(instruction, 0, 7, 65);

        var failure = Assert.Throws<Http3Exception>(() => encoderStream.WriteInbound(instruction));
        Assert.Equal(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, failure.ErrorCode());
        Assert.IsType<QpackException>(failure.InnerException);
        Http3TestUtils.VerifyClose(Http3ErrorCode.QPACK_ENCODER_STREAM_ERROR, parent);
        Assert.Equal(0, dynamicTable.InsertCount());
        FinishStreams(false);
    }

    [Fact]
    public void InsertWithLiteralNameCanBeFollowedByAnotherInstructionInSameRead()
    {
        Setup(64);
        SetDynamicTableCapacity(64);

        ByteBuf first = EncodeInsertWithLiteralName("foo", "bar");
        ByteBuf second = EncodeInsertWithLiteralName("baz", "qux");
        try
        {
            // First instruction complete, second one split right after its name.
            ByteBuf part1 = encoderStream.Alloc().Buffer().WriteBytes(first).WriteBytes(second, 0, 4);
            Assert.False(encoderStream.WriteInbound(part1));
            Assert.Equal(1, dynamicTable.InsertCount());

            ByteBuf part2 = second.ReaderIndex(4).RetainedSlice();
            Assert.False(encoderStream.WriteInbound(part2));
            Assert.Equal(2, dynamicTable.InsertCount());
        }
        finally
        {
            first.Release();
            second.Release();
        }

        FinishStreams(true);
    }

    private void SetDynamicTableCapacity(int capacity)
    {
        ByteBuf buf = encoderStream.Alloc().Buffer();
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0010_0000, 5, capacity);
        Assert.False(encoderStream.WriteInbound(buf));
    }

    private ByteBuf EncodeInsertWithLiteralName(string name, string value)
    {
        ByteBuf buf = encoderStream.Alloc().Buffer();
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0100_0000, 5, name.Length);
        buf.WriteCharSequence(name, Encoding.ASCII);
        QpackUtil.EncodePrefixedInteger(buf, (byte) 0b0000_0000, 7, value.Length);
        buf.WriteCharSequence(value, Encoding.ASCII);
        return buf;
    }

    private void Setup(long maxTableCapacity, QpackHuffmanDecoder huffmanDecoder = null)
    {
        parent = new EmbeddedQuicChannel(true);
        QpackAttributes attributes = new QpackAttributes(parent, false);
        Http3.SetQpackAttributes(parent, attributes);

        dynamicTable = new QpackDecoderDynamicTable();
        QpackDecoder decoder = new QpackDecoder(maxTableCapacity, 0, dynamicTable,
                IQpackDecoderStateSyncStrategy.AckEachInsert());

        QpackEncoderHandler handler = huffmanDecoder == null
            ? new QpackEncoderHandler(maxTableCapacity, decoder)
            : new QpackEncoderHandler(maxTableCapacity, decoder, huffmanDecoder);
        encoderStream = (EmbeddedQuicStreamChannel) parent.CreateStreamAsync(QuicStreamType.UNIDIRECTIONAL, handler)
            .GetAwaiter().GetResult();
        attributes.EncoderStream(encoderStream);

        decoderStream = (EmbeddedQuicStreamChannel) parent.CreateStreamAsync(QuicStreamType.UNIDIRECTIONAL,
                new QpackDecoderHandler(new QpackEncoder(IQpackSensitivityDetector.NEVER_SENSITIVE)))
                .GetAwaiter().GetResult();
        attributes.DecoderStream(decoderStream);
    }

    private void FinishStreams(bool decoderPendingMessage)
    {
        Assert.Equal(decoderPendingMessage, decoderStream.FinishAndReleaseAll(), "Unexpected decoder stream message");
        Assert.False(encoderStream.FinishAndReleaseAll(), "Unexpected encoder stream message");
    }

    private sealed class CountingHuffmanDecoder : QpackHuffmanDecoder
    {
        internal int DecodeCount { get; private set; }

        public override AsciiString Decode(ByteBuf buffer, int length)
        {
            DecodeCount++;
            return base.Decode(buffer, length);
        }
    }
}
