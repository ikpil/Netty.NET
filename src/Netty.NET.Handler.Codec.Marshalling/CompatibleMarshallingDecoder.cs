/*
 * Copyright 2012 The Netty Project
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
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Marshalling;

public class CompatibleMarshallingDecoder : ReplayingDecoder<object>
{
    private const byte TcReset = 0x79;

    protected readonly IUnmarshallerProvider provider;
    protected readonly int maxObjectSize;
    private bool _discardingTooLongFrame;

    /// <summary>
    /// Close the channel when an object exceeds maxObjectSize bytes. Only disable the
    /// limit with int.MaxValue for trusted senders whose objects are known to be small.
    /// </summary>
    public CompatibleMarshallingDecoder(IUnmarshallerProvider provider, int maxObjectSize)
    {
        this.provider = provider;
        this.maxObjectSize = maxObjectSize;
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf buffer, IList<object> @out)
    {
        if (_discardingTooLongFrame)
        {
            buffer.SkipBytes(ActualReadableBytes());
            Checkpoint();
            return;
        }

        IUnmarshaller unmarshaller = provider.GetUnmarshaller(ctx);
        IByteInput input = new ChannelBufferByteInput(buffer);
        if (maxObjectSize != int.MaxValue)
        {
            input = new LimitingByteInput(input, maxObjectSize);
        }

        try
        {
            unmarshaller.Start(input);
            object obj = unmarshaller.ReadObject();
            unmarshaller.Finish();
            @out.Add(obj);
        }
        catch (LimitingByteInput.TooBigObjectException)
        {
            _discardingTooLongFrame = true;
            throw new TooLongFrameException();
        }
        finally
        {
            // A replay interrupts the read when the next fragment has not arrived yet.
            unmarshaller.Close();
        }
    }

    protected override void DecodeLast(IChannelHandlerContext ctx, ByteBuf buffer, IList<object> @out)
    {
        switch (buffer.ReadableBytes())
        {
            case 0:
                return;
            case 1:
                if (buffer.GetByte(buffer.ReaderIndex()) == TcReset)
                {
                    buffer.SkipBytes(1);
                    return;
                }

                break;
        }

        Decode(ctx, buffer, @out);
    }

    public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
    {
        if (cause is TooLongFrameException)
        {
            _ = ctx.CloseAsync();
        }
        else
        {
            base.ExceptionCaught(ctx, cause);
        }
    }
}
