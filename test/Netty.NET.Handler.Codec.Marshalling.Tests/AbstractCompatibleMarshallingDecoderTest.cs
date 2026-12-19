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

using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Marshalling.Tests;

public abstract class AbstractCompatibleMarshallingDecoderTest
{
    private readonly string _testObject = "test";

    [Fact]
    public void TestSimpleUnmarshalling()
    {
        JBossMarshalling.CheckSupported();
        var factory = new JBossMarshalling(CreateMarshallerFactory(), CreateMarshallingConfig());
        var ch = new EmbeddedChannel(CreateDecoder(int.MaxValue));

        byte[] testBytes = Marshal(factory);
        ch.WriteInbound(Input(testBytes));
        Assert.True(ch.Finish());

        string unmarshalled = ch.ReadInbound<string>();
        Assert.Equal(_testObject, unmarshalled);
        Assert.Null(ch.ReadInbound());
    }

    protected virtual ByteBuf Input(byte[] input)
    {
        return Unpooled.WrappedBuffer(input);
    }

    [Fact]
    public void TestFragmentedUnmarshalling()
    {
        JBossMarshalling.CheckSupported();
        var factory = new JBossMarshalling(CreateMarshallerFactory(), CreateMarshallingConfig());
        var ch = new EmbeddedChannel(CreateDecoder(int.MaxValue));

        byte[] testBytes = Marshal(factory);
        ByteBuf buffer = Input(testBytes);
        ByteBuf slice = buffer.ReadRetainedSlice(2);

        ch.WriteInbound(slice);
        ch.WriteInbound(buffer);
        Assert.True(ch.Finish());

        string unmarshalled = ch.ReadInbound<string>();
        Assert.Equal(_testObject, unmarshalled);
        Assert.Null(ch.ReadInbound());
    }

    [Fact]
    public void TestTooBigObject()
    {
        JBossMarshalling.CheckSupported();
        var factory = new JBossMarshalling(CreateMarshallerFactory(), CreateMarshallingConfig());
        IChannelHandler mDecoder = CreateDecoder(4);
        var ch = new EmbeddedChannel(mDecoder);

        byte[] testBytes = Marshal(factory);
        OnTooBigFrame(ch, Input(testBytes));
    }

    private byte[] Marshal(JBossMarshalling factory)
    {
        using var bout = new MemoryStream();
        IMarshaller marshaller = factory.CreateMarshaller();
        marshaller.Start(bout);
        marshaller.WriteObject(_testObject);
        marshaller.Finish();
        marshaller.Close();
        return bout.ToArray();
    }

    protected virtual void OnTooBigFrame(EmbeddedChannel ch, ByteBuf input)
    {
        ch.WriteInbound(input);
        Assert.False(ch.IsActive());
    }

    protected virtual IChannelHandler CreateDecoder(int maxObjectSize)
    {
        return new CompatibleMarshallingDecoder(CreateProvider(CreateMarshallerFactory(),
            CreateMarshallingConfig()), maxObjectSize);
    }

    protected virtual IUnmarshallerProvider CreateProvider(string factory, int config)
    {
        return new DefaultUnmarshallerProvider(new JBossMarshalling(factory, config).CreateUnmarshaller);
    }

    protected abstract string CreateMarshallerFactory();

    protected abstract int CreateMarshallingConfig();
}
