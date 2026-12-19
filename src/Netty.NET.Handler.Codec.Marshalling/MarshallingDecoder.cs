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

using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Marshalling;

public class MarshallingDecoder : LengthFieldBasedFrameDecoder
{
    private readonly IUnmarshallerProvider _provider;

    public MarshallingDecoder(IUnmarshallerProvider provider) : this(provider, 1048576)
    {
    }

    public MarshallingDecoder(IUnmarshallerProvider provider, int maxObjectSize)
        : base(maxObjectSize, 0, 4, 0, 4)
    {
        _provider = provider;
    }

    protected override object Decode(IChannelHandlerContext ctx, ByteBuf @in)
    {
        ByteBuf frame = (ByteBuf)base.Decode(ctx, @in);
        if (frame == null)
        {
            return null;
        }

        IUnmarshaller unmarshaller = _provider.GetUnmarshaller(ctx);
        IByteInput input = new ChannelBufferByteInput(frame);
        try
        {
            unmarshaller.Start(input);
            object obj = unmarshaller.ReadObject();
            unmarshaller.Finish();
            return obj;
        }
        finally
        {
            unmarshaller.Close();
        }
    }

    protected override ByteBuf ExtractFrame(IChannelHandlerContext ctx, ByteBuf buffer, int index, int length)
    {
        return buffer.Slice(index, length);
    }
}
