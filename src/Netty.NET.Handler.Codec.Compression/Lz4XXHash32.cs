/*
 * Copyright 2019 The Netty Project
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
using System.Buffers.Binary;
using System.IO.Hashing;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Compression;

public sealed class Lz4XXHash32 : ByteBufChecksum
{
    private readonly int _seed;
    private bool _used;
    private uint _value;

    public Lz4XXHash32(int seed) : base(sizeof(uint))
    {
        _seed = seed;
    }

    public override void Update(int b)
    {
        throw new NotSupportedException();
    }

    public override void Update(byte[] b, int off, int len)
    {
        Append(b.AsSpan(off, len));
    }

    public override void Update(ByteBuf b, int off, int len)
    {
        Append(CompressionUtil.SafeNioBuffer(b, off, len).Span);
    }

    public override void Append(ReadOnlySpan<byte> source)
    {
        if (_used)
        {
            throw new InvalidOperationException();
        }

        _value = XxHash32.HashToUInt32(source, _seed);
        _used = true;
    }

    public override long GetValue()
    {
        if (!_used)
        {
            throw new InvalidOperationException();
        }

        // lz4-java's block format stores only the low 28 bits.
        return _value & 0x0FFFFFFF;
    }

    protected override void GetCurrentHashCore(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination, (uint)GetValue());
    }

    public override void Reset()
    {
        _used = false;
    }
}
