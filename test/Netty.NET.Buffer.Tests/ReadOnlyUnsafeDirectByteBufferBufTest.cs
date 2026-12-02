/*
 * Copyright 2013 The Netty Project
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
using System.Buffers;
using Netty.NET.Common;

namespace Netty.NET.Buffer.Tests;

public class ReadOnlyUnsafeDirectByteBufferBufTest : ReadOnlyDirectByteBufferBufTest
{
    /**
     * Needs unsafe to run
     */
    // CLR: native memory and pointers need no sun.misc.Unsafe availability probe, so there is no
    // assumeConditions step; the fixture always runs.

    protected override ByteBuf Buffer(ReadOnlyMemory<byte> buffer)
    {
        return new ReadOnlyMemoryByteBuf(UnpooledByteBufAllocator.Default, buffer);
    }

    [Fact]
    public void TestGettersRejectOutOfBoundsIndex()
    {
        ByteBuf buffer = Buffer(Allocate(8));

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetByte(8));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetByte(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetShort(7));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetShortLE(7));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetUnsignedMedium(6));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetUnsignedMediumLE(6));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetInt(5));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetIntLE(5));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLong(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLongLE(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLong(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLong(int.MaxValue - 7));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLong(int.MinValue));
        }
        finally
        {
            buffer.Release();
        }
    }

    [Fact]
    public void TestMemoryAddress()
    {
        Memory<byte> memory = Allocate(8);
        ByteBuf buf = Buffer(memory);

        try
        {
            nint address = ManagedMemoryTest.Address(buf.AsReadOnlyMemory(0, buf.Capacity()));
            Assert.NotEqual(0, address);
            Assert.Equal(ManagedMemoryTest.Address(memory), address);
        }
        finally
        {
            buf.Release();
        }
    }
}
