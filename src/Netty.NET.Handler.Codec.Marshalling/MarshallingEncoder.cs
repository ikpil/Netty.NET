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

[Sharable]
public class MarshallingEncoder : MessageToByteEncoder<object>
{
    private static readonly byte[] LengthPlaceholder = new byte[4];
    private readonly IMarshallerProvider _provider;

    public MarshallingEncoder(IMarshallerProvider provider) : base(typeof(object))
    {
        _provider = provider;
    }

    protected override void Encode(IChannelHandlerContext ctx, object msg, ByteBuf @out)
    {
        IMarshaller marshaller = _provider.GetMarshaller(ctx);
        int lengthPos = @out.WriterIndex();
        @out.WriteBytes(LengthPlaceholder);

        var output = new ByteBufOutputStream(@out);
        marshaller.Start(output);
        marshaller.WriteObject(msg);
        marshaller.Finish();
        marshaller.Close();

        @out.SetInt(lengthPos, @out.WriterIndex() - lengthPos - 4);
    }
}
