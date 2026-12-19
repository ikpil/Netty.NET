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

public abstract class AbstractCompatibleMarshallingEncoderTest
{
    [Fact]
    public void TestMarshalling()
    {
        JBossMarshalling.CheckSupported();

        string testObject = "test";
        var factory = new JBossMarshalling(CreateMarshallerFactory(), CreateMarshallingConfig());
        var ch = new EmbeddedChannel(CreateEncoder());

        ch.WriteOutbound(testObject);
        Assert.True(ch.Finish());

        ByteBuf buffer = ch.ReadOutbound<ByteBuf>();
        try
        {
            (string read, int next) = factory.Unmarshal(Truncate(buffer));
            Assert.Equal(testObject, read);
            Assert.Equal(-1, next);
            Assert.Null(ch.ReadOutbound());
        }
        finally
        {
            buffer.Release();
        }
    }

    protected virtual ByteBuf Truncate(ByteBuf buf)
    {
        return buf;
    }

    protected virtual IChannelHandler CreateEncoder()
    {
        return new CompatibleMarshallingEncoder(CreateProvider());
    }

    protected virtual IMarshallerProvider CreateProvider()
    {
        var factory = new JBossMarshalling(CreateMarshallerFactory(), CreateMarshallingConfig());
        return new DefaultMarshallerProvider(factory.CreateMarshaller);
    }

    protected abstract string CreateMarshallerFactory();

    protected abstract int CreateMarshallingConfig();
}
