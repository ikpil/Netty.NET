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
using System.Buffers;
using System.Collections.Generic;
using Netty.NET.Common;

namespace Netty.NET.Buffer.Tests;

public class CompositeByteBufDiscardTest
{
    private sealed class Storage : IDisposable
    {
        public readonly NativeMemoryAllocator Native = new();
        public readonly IByteBufAllocator Allocator;
        public Storage(bool pooled, bool direct)
        {
            Allocator = pooled
                ? new PooledByteBufAllocator(direct, pageSize: 4096, maxOrder: 1, nativeAllocator: Native)
                : new UnpooledByteBufAllocator(direct, Native);
        }

        public void Dispose()
        {
            (Allocator as IDisposable)?.Dispose();
            Assert.Equal(0, Native.ReservedBytes);
        }
    }
    public static IEnumerable<object[]> Providers()
    {
        foreach (bool pooled in new[] { false, true })
        {
            foreach (bool direct in new[] { false, true })
            {
                yield return [pooled, direct];
            }
        }
    }

    public static IEnumerable<object[]> TailGrowths()
    {
        foreach (object[] provider in Providers())
        {
            foreach (bool littleEndian in new[] { false, true })
            {
                yield return [provider[0], provider[1], littleEndian];
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestReleasesItsComponents(bool pooled, bool direct)
    {
        using var s = new Storage(pooled, direct);
        ByteBuf buffer = s.Allocator.Buffer(); // 1
        buffer.WriteBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        ByteBuf s1 = buffer.ReadSlice(2).Retain(); // 2
        ByteBuf s2 = s1.ReadSlice(2).Retain(); // 3
        ByteBuf s3 = s2.ReadSlice(2).Retain(); // 4
        ByteBuf s4 = s3.ReadSlice(2).Retain(); // 5
        CompositeByteBuf composite = s.Allocator.CompositeBuffer().AddComponent(s1).AddComponents(s2, s3, s4);

        try
        {
            Assert.Equal(1, composite.RefCnt());
            Assert.Equal(5, buffer.RefCnt());
            Assert.Equal(4, composite.NumComponents());
            Assert.Equal(2, composite.Capacity());
            Assert.Equal(0, composite.WriterIndex());
            // releasing composite should release the 4 components
            Assert.True(composite.Release());
            Assert.Equal(0, composite.RefCnt());
            Assert.Equal(1, buffer.RefCnt());
            Assert.Equal(1, s4.RefCnt());
            Assert.Equal(2, buffer.ReaderIndex());
            // last remaining ref to buffer
            Assert.True(buffer.Release());
            Assert.Equal(0, buffer.RefCnt());
            Assert.All(new[] { s1, s2, s3, s4 }, view => Assert.Equal(0, view.RefCnt()));
        }
        finally
        {
            if (composite.RefCnt() > 0)
            {
                composite.Release();
            }

            if (buffer.RefCnt() > 0)
            {
                buffer.Release(buffer.RefCnt());
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestReleasesItsComponents2AcrossProviders(bool pooled, bool direct)
    {
        using var s = new Storage(pooled, direct);
        // It is important to use a pooled allocator here to ensure
        // the slices returned by readRetainedSlice are of type
        // PooledSlicedByteBuf, which maintains an independent refcount
        // (so that we can be sure to cover this case)
        ByteBuf buffer = s.Allocator.Buffer(); // 1
        buffer.WriteBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        // use readRetainedSlice this time - produces different kind of slices
        ByteBuf s1 = buffer.ReadRetainedSlice(2); // 2
        ByteBuf s2 = s1.ReadRetainedSlice(2); // 3
        ByteBuf s3 = s2.ReadRetainedSlice(2); // 4
        ByteBuf s4 = s3.ReadRetainedSlice(2); // 5
        CompositeByteBuf composite = new UnpooledByteBufAllocator(direct, s.Native).CompositeBuffer()
            .AddComponent(s1).AddComponents(s2, s3, s4);

        try
        {
            Assert.Equal(1, composite.RefCnt());
            Assert.Equal(pooled ? 2 : 5, buffer.RefCnt());
            Assert.All(new[] { s1, s2, s3 }, view => Assert.Equal(pooled ? 2 : 5, view.RefCnt()));
            Assert.Equal(pooled ? 1 : 5, s4.RefCnt());
            Assert.Equal(4, composite.NumComponents());
            Assert.Equal(2, composite.Capacity());
            // releasing composite should release the 4 components
            Assert.True(composite.Release());
            Assert.Equal(0, composite.RefCnt());
            Assert.Equal(1, buffer.RefCnt());
            Assert.All(new[] { s1, s2, s3, s4 }, view => Assert.Equal(pooled ? 0 : 1, view.RefCnt()));
            // last remaining ref to buffer
            Assert.True(buffer.Release());
            Assert.Equal(0, buffer.RefCnt());
            Assert.All(new[] { s1, s2, s3, s4 }, view => Assert.Equal(0, view.RefCnt()));
        }
        finally
        {
            if (composite.RefCnt() > 0)
            {
                composite.Release();
            }

            if (buffer.RefCnt() > 0)
            {
                buffer.Release(buffer.RefCnt());
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestReleasesOnShrinkAcrossProviders(bool pooled, bool direct)
    {
        using var s = new Storage(pooled, direct);
        ByteBuf b1 = s.Allocator.Buffer(2).WriteShort(1);
        ByteBuf b2 = s.Allocator.Buffer(2).WriteShort(2);
        // composite takes ownership of s1 and s2
        CompositeByteBuf composite = s.Allocator.CompositeBuffer().AddComponents(b1, b2);

        try
        {
            Assert.Equal(4, composite.Capacity());
            // reduce capacity down to two, will drop the second component
            composite.Capacity(2);
            Assert.Equal(2, composite.Capacity());
            Assert.Equal(1, composite.NumComponents());
            Assert.Equal(1, b1.RefCnt());
            Assert.Equal(0, b2.RefCnt());
            Assert.Equal(1, composite.GetShort(0));
            // releasing composite should release the components
            Assert.True(composite.Release());
            Assert.Equal(0, composite.RefCnt());
            Assert.Equal(0, b1.RefCnt());
            Assert.Equal(0, b2.RefCnt());
        }
        finally
        {
            if (composite.RefCnt() > 0)
            {
                composite.Release();
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestReleasesOnShrink2AcrossProviders(bool pooled, bool direct)
    {
        using var s = new Storage(pooled, direct);
        // It is important to use a pooled allocator here to ensure
        // the slices returned by readRetainedSlice are of type
        // PooledSlicedByteBuf, which maintains an independent refcount
        // (so that we can be sure to cover this case)
        ByteBuf buffer = s.Allocator.Buffer().WriteShort(1).WriteShort(2);
        ByteBuf b1 = buffer.ReadRetainedSlice(2);
        ByteBuf b2 = b1.RetainedSlice(b1.ReaderIndex(), 2);
        // composite takes ownership of b1 and b2
        CompositeByteBuf composite = new UnpooledByteBufAllocator(direct, s.Native).CompositeBuffer().AddComponents(b1, b2);

        try
        {
            Assert.Equal(4, composite.Capacity());
            Assert.Equal(pooled ? 2 : 3, buffer.RefCnt());
            Assert.Equal(pooled ? 2 : 3, b1.RefCnt());
            // reduce capacity down to two, will drop the second component
            composite.Capacity(2);
            Assert.Equal(2, composite.Capacity());
            Assert.Equal(1, b1.GetShort(0));
            Assert.Equal(pooled ? 1 : 2, b1.RefCnt());
            Assert.Equal(pooled ? 0 : 2, b2.RefCnt());
            // releasing composite should release the components
            Assert.True(composite.Release());
            Assert.Equal(0, composite.RefCnt());
            Assert.Equal(pooled ? 0 : 1, b1.RefCnt());
            Assert.Equal(pooled ? 0 : 1, b2.RefCnt());
            // release last remaining ref to buffer
            Assert.True(buffer.Release());
            Assert.Equal(0, buffer.RefCnt());
            Assert.Equal(0, b1.RefCnt());
            Assert.Equal(0, b2.RefCnt());
        }
        finally
        {
            if (composite.RefCnt() > 0)
            {
                composite.Release();
            }

            if (buffer.RefCnt() > 0)
            {
                buffer.Release(buffer.RefCnt());
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestDiscardSomeReadBytesCorrectlyUpdatesLastAccessedAcrossProviders(bool pooled, bool direct)
    {
        TestDiscardCorrectlyUpdatesLastAccessed(pooled, direct, true);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestDiscardReadBytesCorrectlyUpdatesLastAccessedAcrossProviders(bool pooled, bool direct)
    {
        TestDiscardCorrectlyUpdatesLastAccessed(pooled, direct, false);
    }

    private static void TestDiscardCorrectlyUpdatesLastAccessed(bool pooled, bool direct, bool discardSome)
    {
        bool some = discardSome;
        using var s = new Storage(pooled, direct);
        CompositeByteBuf composite = s.Allocator.CompositeBuffer();
        var sources = new List<ByteBuf>();

        void Discard()
        {
            if (some)
            {
                composite.DiscardSomeReadBytes();
            }
            else
            {
                composite.DiscardReadBytes();
            }
        }

        try
        {
            for (int i = 0; i < 4; ++i)
            {
                ByteBuf source = s.Allocator.Buffer().WriteInt(i);
                sources.Add(source);
                composite.AddComponent(source, true);
            }

            // Skip the first 2 bytes which means even if we call discard*ReadBytes() later we can no drop the first
            // component as it is still used.
            composite.SkipBytes(2);
            Discard();
            Assert.Equal(4, composite.NumComponents());
            Assert.Equal(some ? 2 : 0, composite.ReaderIndex());
            Assert.Equal(some ? 16 : 14, composite.Capacity());
            // Now skip 3 bytes which means we should be able to drop the first component on the next discard*ReadBytes()
            // call.
            composite.SkipBytes(3);
            Discard();
            Assert.Equal(3, composite.NumComponents());
            Assert.Equal(0, sources[0].RefCnt());
            // Now skip again 3 bytes which should bring our readerIndex == start of the 3 component.
            composite.SkipBytes(3);
            // Read one int (4 bytes) which should bring our readerIndex == start of the 4 component.
            Assert.Equal(2, composite.ReadInt());
            Discard();
            // Now all except the last component should have been dropped / released.
            Assert.Equal(1, composite.NumComponents());
            Assert.Equal(3, composite.ReadInt());
            Discard();
            Assert.Equal(0, composite.NumComponents());
            Assert.Equal(0, composite.Capacity());
            Assert.Equal(0, composite.ReaderIndex());
            Assert.Equal(0, composite.WriterIndex());
            // These should have been released already.
            Assert.All(sources, source => Assert.Equal(0, source.RefCnt()));
            Assert.True(composite.Release());
        }
        finally
        {
            if (composite.RefCnt() > 0)
            {
                composite.Release();
            }
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestDiscardReadBytes3(bool pooled, bool direct)
    {
        using var storage = new Storage(pooled, direct);
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        ByteBuf contiguous = storage.Allocator.Buffer(10, 10).WriteBytes(data);
        ByteBuf first = storage.Allocator.Buffer(10, 10).WriteBytes(data).Slice(0, 5);
        ByteBuf second = storage.Allocator.Buffer(10, 10).WriteBytes(data).Slice(5, 5);
        CompositeByteBuf composite = storage.Allocator.CompositeBuffer().AddComponents(new[] { first, second }, true);

        try
        {
            contiguous.SkipBytes(6).MarkReaderIndex();
            composite.SkipBytes(6).MarkReaderIndex();
            Assert.Equal(contiguous.ReaderIndex(), composite.ReaderIndex());
            contiguous.ReaderIndex(contiguous.ReaderIndex() - 1);
            composite.ReaderIndex(composite.ReaderIndex() - 1);
            Assert.Equal(contiguous.ReaderIndex(), composite.ReaderIndex());
            contiguous.WriterIndex(contiguous.WriterIndex() - 1);
            contiguous.MarkWriterIndex();
            composite.WriterIndex(composite.WriterIndex() - 1);
            composite.MarkWriterIndex();
            Assert.Equal(contiguous.WriterIndex(), composite.WriterIndex());
            contiguous.WriterIndex(contiguous.WriterIndex() + 1);
            composite.WriterIndex(composite.WriterIndex() + 1);
            Assert.Equal(contiguous.WriterIndex(), composite.WriterIndex());
            Assert.True(ByteBufUtil.Equals(contiguous, composite));
            // now discard
            contiguous.DiscardReadBytes();
            composite.DiscardReadBytes();
            Assert.Equal(contiguous.ReaderIndex(), composite.ReaderIndex());
            Assert.Equal(contiguous.WriterIndex(), composite.WriterIndex());
            Assert.True(ByteBufUtil.Equals(contiguous, composite));
            Assert.Equal(new byte[] { 6, 7, 8, 9, 10 }, composite.ReadableSequence.ToArray());
            Assert.Equal(0, first.RefCnt());
            Assert.Equal(1, second.RefCnt());
            Assert.Equal(10, contiguous.Capacity());
            Assert.Equal(5, composite.Capacity());
            contiguous.ResetReaderIndex();
            composite.ResetReaderIndex();
            Assert.Equal(contiguous.ReaderIndex(), composite.ReaderIndex());
            Assert.Equal(1, composite.ReaderIndex());
            contiguous.ResetWriterIndex();
            composite.ResetWriterIndex();
            Assert.Equal(contiguous.WriterIndex(), composite.WriterIndex());
            Assert.Equal(4, composite.WriterIndex());
            Assert.True(ByteBufUtil.Equals(contiguous, composite));
            Assert.Equal(new byte[] { 7, 8, 9 }, composite.ReadableSequence.ToArray());
        }
        finally
        {
            contiguous.Release();
            composite.Release();
        }

        Assert.Equal(0, first.RefCnt());
        Assert.Equal(0, second.RefCnt());
    }

    // See https://github.com/netty/netty/issues/1976
    [Theory]
    [MemberData(nameof(TailGrowths))]
    public void TestDiscardSomeReadBytes(bool pooled, bool direct, bool littleEndian)
    {
        using var storage = new Storage(pooled, direct);
        CompositeByteBuf composite = storage.Allocator.CompositeBuffer();
        var sources = new List<ByteBuf>();

        try
        {
            const int length = 8 * 4;
            var expected = new byte[length];

            for (int i = 0; i < length; i += 4)
            {
                ByteBuf source = storage.Allocator.Buffer();
                sources.Add(source);

                if (littleEndian)
                {
                    source.WriteIntLE(i);
                }
                else
                {
                    source.WriteInt(i);
                }

                composite.Capacity(composite.WriterIndex());
                composite.AddComponent(source);
                composite.WriterIndex(i + 4);
                expected[littleEndian ? i : i + 3] = (byte)i;
            }

            composite.WriteByte(1);
            Assert.Equal(64, composite.Capacity());
            var actual = new byte[length];
            composite.ReadBytes(actual);
            Assert.Equal(expected, actual);
            Assert.Equal(1, composite.ReadByte());
            Assert.Equal(33, composite.ReaderIndex());
            Assert.Equal(33, composite.WriterIndex());
            Assert.Same(composite, composite.DiscardSomeReadBytes());
            Assert.Equal(1, composite.NumComponents());
            Assert.Equal(32, composite.Capacity());
            Assert.Equal(1, composite.ReaderIndex());
            Assert.Equal(1, composite.WriterIndex());
            Assert.Equal(0, composite.ReadableBytes());
            Assert.All(sources, source => Assert.Equal(0, source.RefCnt()));
        }
        finally
        {
            composite.Release();
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TestEmptyBuffer(bool pooled, bool direct)
    {
        using var storage = new Storage(pooled, direct);
        ByteBuf first = storage.Allocator.Buffer(2, 2).WriteBytes(new byte[] { 1, 2 });
        ByteBuf second = storage.Allocator.Buffer(2, 2).WriteBytes(new byte[] { 3, 4 });
        CompositeByteBuf composite = storage.Allocator.CompositeBuffer().AddComponents(new[] { first, second }, true);

        try
        {
            var data = new byte[4];
            Assert.Same(composite, composite.ReadBytes(data));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, data);
            Assert.Same(composite, composite.ReadBytes(Array.Empty<byte>()));
            Assert.Equal(4, composite.ReaderIndex());
            Assert.Equal(4, composite.WriterIndex());
            Assert.Equal(4, composite.Capacity());
            Assert.Equal(1, first.RefCnt());
            Assert.Equal(1, second.RefCnt());
        }
        finally
        {
            composite.Release();
        }

        Assert.Equal(0, first.RefCnt());
        Assert.Equal(0, second.RefCnt());
    }

    // Test for https://github.com/netty/netty/issues/1060
    [Theory]
    [MemberData(nameof(Providers))]
    public void TestReadWithEmptyCompositeBuffer(bool pooled, bool direct)
    {
        using var storage = new Storage(pooled, direct);
        CompositeByteBuf composite = storage.Allocator.CompositeBuffer();

        try
        {
            Assert.Equal(0, composite.NumComponents());
            Assert.Equal(0, composite.Capacity());

            for (int i = 0; i < 65; ++i)
            {
                composite.WriteByte(1);
                Assert.Equal(1, composite.ReadByte());
                Assert.Equal(i + 1, composite.ReaderIndex());
                Assert.Equal(i + 1, composite.WriterIndex());
                Assert.Equal(0, composite.ReadableBytes());
            }

            Assert.Equal(128, composite.Capacity());
            Assert.Equal(2, composite.NumComponents());
        }
        finally
        {
            Assert.True(composite.Release());
        }
    }
}
