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
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Codec;

namespace Netty.NET.Handler.Codec.Tests;

public class ReplayingDecoderByteBufTest
{
    [Fact]
    public void IndicesUseCumulationWhileReadableCapacityCanReplay()
    {
        ByteBuf cumulation = Unpooled.Buffer(8).WriteByte(0x31).WriteByte(0x32);
        try
        {
            var replaying = new ReplayingDecoderByteBuf(cumulation);
            ByteBuf buffer = replaying;

            Assert.Equal(2, buffer.WriterIndex());
            Assert.Equal(int.MaxValue, buffer.Capacity());
            Assert.Equal(int.MaxValue, buffer.MaxCapacity());
            Assert.Equal(int.MaxValue, buffer.ReadableBytes());
            Assert.Same(buffer, buffer.ReaderIndex(1));
            Assert.Equal(1, cumulation.ReaderIndex());
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.ReaderIndex(3));

            ByteBuf wrapper = Unpooled.UnreleasableBuffer(buffer);
            Assert.Equal(2, wrapper.WriterIndex());
            Assert.Same(wrapper, wrapper.ReaderIndex(0));
            Assert.Equal(0, buffer.ReaderIndex());
            buffer.ReaderIndex(1);

            Assert.Same(buffer, buffer.MarkReaderIndex());
            cumulation.ReaderIndex(2);
            Assert.Same(buffer, buffer.ResetReaderIndex());
            Assert.Equal(1, cumulation.ReaderIndex());

            Assert.Throws<NotSupportedException>(() => buffer.WriterIndex(1));
            Assert.Throws<NotSupportedException>(() => buffer.SetIndex(0, 1));
            Assert.Throws<NotSupportedException>(() => buffer.Clear());
            Assert.Throws<NotSupportedException>(() => buffer.MarkWriterIndex());
            Assert.Throws<NotSupportedException>(() => buffer.ResetWriterIndex());

            replaying.Terminate();
            Assert.Equal(2, buffer.WriterIndex());
            Assert.Equal(8, buffer.Capacity());
            Assert.Equal(8, buffer.MaxCapacity());
            Assert.Equal(1, buffer.ReadableBytes());
            Assert.True(buffer.IsReadable());
            Assert.False(buffer.IsWritable());
            Assert.Equal(0, buffer.WritableBytes());
            Assert.Equal(0, buffer.MaxWritableBytes());
        }
        finally
        {
            cumulation.Release();
        }
    }

    /**
     * See https://github.com/netty/netty/issues/445
     */
    [Fact]
    public void TestGetUnsignedByte()
    {
        ByteBuf buf = Unpooled.CopiedBuffer("TestBuffer", Encoding.Latin1);
        ReplayingDecoderByteBuf buffer = new ReplayingDecoderByteBuf(buf);

        bool error;
        int i = 0;

        try
        {
            for (;;)
            {
                buffer.GetByte(i);
                i++;
            }
        }
        catch (Signal)
        {
            error = true;
        }

        Assert.True(error);
        Assert.Equal(10, i);

        buf.Release();
    }

    /**
     * See https://github.com/netty/netty/issues/445
     */
    [Fact]
    public void TestGetByte()
    {
        ByteBuf buf = Unpooled.CopiedBuffer("TestBuffer", Encoding.Latin1);
        ReplayingDecoderByteBuf buffer = new ReplayingDecoderByteBuf(buf);

        bool error;
        int i = 0;

        try
        {
            for (;;)
            {
                buffer.GetByte(i);
                i++;
            }
        }
        catch (Signal)
        {
            error = true;
        }

        Assert.True(error);
        Assert.Equal(10, i);

        buf.Release();
    }

    /**
     * See https://github.com/netty/netty/issues/445
     */
    [Fact]
    public void TestGetBoolean()
    {
        ByteBuf buf = Unpooled.Buffer(10);

        while (buf.IsWritable())
        {
            buf.WriteBoolean(true);
        }

        ReplayingDecoderByteBuf buffer = new ReplayingDecoderByteBuf(buf);

        bool error;
        int i = 0;

        try
        {
            for (;;)
            {
                buffer.GetBoolean(i);
                i++;
            }
        }
        catch (Signal)
        {
            error = true;
        }

        Assert.True(error);
        Assert.Equal(10, i);

        buf.Release();
    }

    // See https://github.com/netty/netty/issues/13455
    [Fact]
    public void TestRetainedSlice()
    {
        ByteBuf buf = Unpooled.Buffer(10);
        int i = 0;

        while (buf.IsWritable())
        {
            buf.WriteByte(i++);
        }

        ReplayingDecoderByteBuf buffer = new ReplayingDecoderByteBuf(buf);
        ByteBuf slice = buffer.RetainedSlice(0, 4);
        Assert.Equal(2, slice.RefCnt());

        i = 0;

        while (slice.IsReadable())
        {
            Assert.Equal(i++, slice.ReadByte());
        }

        slice.Release();
        buf.Release();
        Assert.Equal(0, slice.RefCnt());
        Assert.Equal(0, buf.RefCnt());
        Assert.Equal(0, buffer.RefCnt());
    }
}
