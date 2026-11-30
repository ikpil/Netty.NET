/*
 * Copyright 2015 The Netty Project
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

namespace Netty.NET.Handler.Codec.Protobuf;

/**
 * An encoder that prepends the Google Protocol Buffers
 * <a href="https://developers.google.com/protocol-buffers/docs/encoding?csw=1#varints">Base
 * 128 Varints</a> integer length field. For example:
 * <pre>
 * BEFORE ENCODE (300 bytes)       AFTER ENCODE (302 bytes)
 * +---------------+               +--------+---------------+
 * | Protobuf Data |-------------->| Length | Protobuf Data |
 * |  (300 bytes)  |               | 0xAC02 |  (300 bytes)  |
 * +---------------+               +--------+---------------+
 * </pre> *
 *
 * @see CodedOutputStream
 * @see CodedOutputByteBufferNano
 */
[Sharable]
public class ProtobufVarint32LengthFieldPrepender : MessageToByteEncoder<ByteBuf>
{

    public ProtobufVarint32LengthFieldPrepender() : base(typeof(ByteBuf))
    {
    }

    protected override void Encode(
            IChannelHandlerContext ctx, ByteBuf msg, ByteBuf @out)
    {
        int bodyLen = msg.ReadableBytes();
        int headerLen = ComputeRawVarint32Size(bodyLen);
        @out.EnsureWritable(headerLen + bodyLen);
        WriteRawVarint32(@out, bodyLen);
        @out.WriteBytes(msg, msg.ReaderIndex(), bodyLen);
    }

    /**
     * Writes protobuf varint32 to (@link ByteBuf).
     * @param out to be written to
     * @param value to be written
     */
    internal static void WriteRawVarint32(ByteBuf @out, int value)
    {
        while (true)
        {
            if ((value & ~0x7F) == 0)
            {
                @out.WriteByte(value);
                return;
            }
            else
            {
                @out.WriteByte((value & 0x7F) | 0x80);
                value >>>= 7;
            }
        }
    }

    /**
     * Computes size of protobuf varint32 after encoding.
     * @param value which is to be encoded.
     * @return size of value encoded as protobuf varint32.
     */
    internal static int ComputeRawVarint32Size(int value)
    {
        if ((value & (unchecked((int) 0xffffffff) <<  7)) == 0)
        {
            return 1;
        }
        if ((value & (unchecked((int) 0xffffffff) << 14)) == 0)
        {
            return 2;
        }
        if ((value & (unchecked((int) 0xffffffff) << 21)) == 0)
        {
            return 3;
        }
        if ((value & (unchecked((int) 0xffffffff) << 28)) == 0)
        {
            return 4;
        }

        return 5;
    }
}
