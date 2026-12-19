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
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Marshalling;

internal sealed class ChannelBufferByteInput : IByteInput
{
    private readonly ByteBuf _buffer;

    internal ChannelBufferByteInput(ByteBuf buffer)
    {
        _buffer = buffer;
    }

    public void Close()
    {
    }

    public int Available()
    {
        return _buffer.ReadableBytes();
    }

    public int Read()
    {
        return _buffer.IsReadable() ? _buffer.ReadByte() : -1;
    }

    public int Read(byte[] dst, int dstIndex, int length)
    {
        int available = Available();
        if (available == 0)
        {
            return -1;
        }

        length = Math.Min(available, length);
        _buffer.ReadBytes(dst.AsSpan(dstIndex, length));
        return length;
    }

    public long Skip(long bytes)
    {
        int readable = _buffer.ReadableBytes();
        if (readable < bytes)
        {
            bytes = readable;
        }

        _buffer.ReaderIndex((int)(_buffer.ReaderIndex() + bytes));
        return bytes;
    }
}
