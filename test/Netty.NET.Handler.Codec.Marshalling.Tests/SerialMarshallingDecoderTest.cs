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
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Marshalling.Tests;

public class SerialMarshallingDecoderTest : SerialCompatibleMarshallingDecoderTest
{
    protected override ByteBuf Input(byte[] input)
    {
        ByteBuf length = Unpooled.Buffer(4);
        length.WriteInt(input.Length);
        return Unpooled.WrappedBuffer(length, Unpooled.WrappedBuffer(input));
    }

    protected override IChannelHandler CreateDecoder(int maxObjectSize)
    {
        return new MarshallingDecoder(CreateProvider(CreateMarshallerFactory(),
            CreateMarshallingConfig()), maxObjectSize);
    }

    protected override void OnTooBigFrame(EmbeddedChannel ch, ByteBuf input)
    {
        Assert.Throws<TooLongFrameException>(() => ch.WriteInbound(input));
    }
}
