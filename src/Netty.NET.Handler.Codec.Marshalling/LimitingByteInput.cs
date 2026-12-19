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
using System.IO;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec.Marshalling;

internal sealed class LimitingByteInput : IByteInput
{
    private readonly IByteInput _input;
    private readonly long _limit;
    private long _read;

    internal LimitingByteInput(IByteInput input, long limit)
    {
        _input = input;
        _limit = ObjectUtil.CheckPositive(limit, "limit");
    }

    public void Close()
    {
    }

    public int Available()
    {
        return Readable(_input.Available());
    }

    public int Read()
    {
        if (Readable(1) > 0)
        {
            int b = _input.Read();
            _read++;
            return b;
        }

        throw new TooBigObjectException();
    }

    public int Read(byte[] array, int offset, int length)
    {
        int readable = Readable(length);
        if (readable > 0)
        {
            int i = _input.Read(array, offset, readable);
            _read += i;
            return i;
        }

        throw new TooBigObjectException();
    }

    public long Skip(long bytes)
    {
        int readable = Readable((int)bytes);
        if (readable > 0)
        {
            long i = _input.Skip(readable);
            _read += i;
            return i;
        }

        throw new TooBigObjectException();
    }

    private int Readable(int length)
    {
        return (int)Math.Min(length, _limit - _read);
    }

    internal sealed class TooBigObjectException : IOException
    {
    }
}
