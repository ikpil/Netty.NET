/*
 * Copyright 2024 The Netty Project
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

namespace Netty.NET.Buffer.Tests;

public abstract class AbstractAdaptiveByteBufTest : AbstractPooledByteBufTest
{
    // CLR: the source's per-instance field `new AdaptiveByteBufAllocator()` becomes the fixture allocator passed to
    // AbstractByteBufTest.Init, over the fixture's own NativeMemoryAllocator so Dispose can prove every native
    // reservation returned. lowMemory: false is the source IS_LOW_MEM value on hosts above its 512 MiB budget
    // (src/Netty.NET.Buffer/AdaptivePoolingAllocator.cs IS_LOW_MEM), pinned so small hosts run the same chunks.
    protected AbstractAdaptiveByteBufTest()
    {
        Init(new AdaptiveByteBufAllocator(false, lowMemory: false, nativeAllocator: Native));
    }

    protected sealed override ByteBuf Alloc(int length, int maxCapacity)
    {
        return Alloc((AdaptiveByteBufAllocator)Allocator, length, maxCapacity);
    }

    protected abstract ByteBuf Alloc(AdaptiveByteBufAllocator allocator, int length, int maxCapacity);

    [Fact(Skip = "Assumes the ByteBuf can be cast to PooledByteBuf")]
    public override void TestMaxFastWritableBytes()
    {
    }

    [Fact(Skip = "Assumes the ByteBuf can be cast to PooledByteBuf")]
    public override void TestEnsureWritableDoesntGrowTooMuch()
    {
    }

    [Fact]
    public void TestSetBytesFromBuffersOfOtherKinds()
    {
        byte[] bytes = new byte[64];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte) (i + 1);
        }

        ByteBuf pooledDirect = PooledByteBufAllocator.Default.DirectBuffer(72).WriteZero(8).WriteBytes(bytes);
        ByteBuf unpooledHeap = Unpooled.Buffer(72).WriteZero(8).WriteBytes(bytes);
        ByteBuf adaptive = Alloc(72, 72).WriteZero(8).WriteBytes(bytes);
        CompositeByteBuf composite = Unpooled.CompositeBuffer().AddComponents(new[]
        {
            Unpooled.DirectBuffer(32).WriteBytes(bytes.AsSpan(0, 32)),
            Unpooled.Buffer(32).WriteBytes(bytes.AsSpan(32, 32)),
        }, increaseWriterIndex: true);
        ByteBuf wrappedHeap = Unpooled.WrappedBuffer(bytes);
        ByteBuf[] sources =
        {
            pooledDirect.Slice(8, 64),
            unpooledHeap.Slice(8, 64),
            adaptive.Slice(8, 64),
            composite,
            wrappedHeap.AsReadOnly(),
        };

        ByteBuf target = Alloc(128, 128);
        try
        {
            foreach (ByteBuf source in sources)
            {
                target.Clear().WriteZero(128);
                target.SetBytes(16, source, 4, 40);

                for (int i = 0; i < 128; i++)
                {
                    byte expected = i >= 16 && i < 56 ? bytes[i - 16 + 4] : (byte) 0;
                    Assert.Equal(expected, target.GetByte(i));
                }

                Assert.Equal(0, source.ReaderIndex());
                Assert.Equal(64, source.WriterIndex());
            }

            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => target.SetBytes(0, sources[0], 40, 40));
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => target.SetBytes(100, sources[0], 0, 40));
        }
        finally
        {
            target.Release();
            pooledDirect.Release();
            unpooledHeap.Release();
            adaptive.Release();
            composite.Release();
            wrappedHeap.Release();
        }
    }
}
