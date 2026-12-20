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

namespace Netty.NET.Buffer;

/**
 * Big endian Java heap buffer implementation. It is recommended to use
 * {@link UnpooledByteBufAllocator#heapBuffer(int, int)}, {@link Unpooled#buffer(int)} and
 * {@link Unpooled#wrappedBuffer(byte[])} instead of calling the constructor explicitly.
 */
public class UnpooledHeapByteBuf : AbstractReferenceCountedByteBuf
{
    private byte[] _array;
    private readonly IByteBufAllocator _bufferAllocator;
    private readonly UnpooledByteBufAllocator.UnpooledByteBufAllocatorMetric _metric;
    public override IByteBufAllocator Alloc()
    {
        return _bufferAllocator;
    }

/**
     * Creates a new heap buffer with a newly allocated byte array.
     *
     * @param initialCapacity the initial capacity of the underlying byte array
     * @param maxCapacity the max capacity of the underlying byte array
     */
    public UnpooledHeapByteBuf(int initialCapacity = 256, int maxCapacity = int.MaxValue)
        : this(UnpooledByteBufAllocator.Default, initialCapacity, maxCapacity)
    {
    }

    public UnpooledHeapByteBuf(IByteBufAllocator allocator, int initialCapacity, int maxCapacity)
        : this(allocator, initialCapacity, maxCapacity, null)
    {
    }

    internal UnpooledHeapByteBuf(IByteBufAllocator allocator, int initialCapacity, int maxCapacity,
        UnpooledByteBufAllocator.UnpooledByteBufAllocatorMetric metric) : base(maxCapacity)
    {
        ArgumentNullException.ThrowIfNull(allocator);

        _bufferAllocator = allocator;
        if (initialCapacity < 0 || initialCapacity > maxCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        }

        _array = new byte[initialCapacity];
        _metric = metric;
        _metric?.AddHeap(_array.Length);
    }

/**
     * Creates a new heap buffer with an existing byte array.
     *
     * @param initialArray the initial underlying byte array
     * @param maxCapacity the max capacity of the underlying byte array
     */
    internal UnpooledHeapByteBuf(byte[] initialArray) : base(GetLength(initialArray))
    {
        _bufferAllocator = UnpooledByteBufAllocator.Default;
        _array = initialArray;
        SetIndex(0, initialArray.Length);
    }

    private static int GetLength(byte[] array)
    {
        ArgumentNullException.ThrowIfNull(array);

        return array.Length;
    }

    internal override byte GetByteUnchecked(int index)
    {
        if (GetType() != typeof(UnpooledHeapByteBuf))
        {
            return ReadByteCore(index);
        }

        return _array[index];
    }

    internal override void SetByteUnchecked(int index, int value)
    {
        if (GetType() != typeof(UnpooledHeapByteBuf))
        {
            WriteByteCore(index, value);
            return;
        }

        _array[index] = unchecked((byte)value);
    }

    protected override Memory<byte> GetMemoryCore(int index, int length)
    {
        return _array.AsMemory(index, length);
    }

    public override bool IsContiguous()
    {
        return true;
    }

    public override bool IsDirect()
    {
        return false;
    }

    public override int Capacity()
    {
        return _array.Length;
    }

    public override ByteBuf Capacity(int value)
    {
        CheckNewCapacity(value);
        if (value == _array.Length)
        {
            return this;
        }

        byte[] replacement = new byte[value];
        _array.AsSpan(0, Math.Min(value, _array.Length)).CopyTo(replacement);
        // Publish only after successful allocation/copy; failure retains old data and indices.
        int previousCapacity = _array.Length;
        _array = replacement;
        _metric?.AddHeap((long)value - previousCapacity);
        TrimIndicesToCapacity(value);
        return this;
    }

    public override ByteBuf Copy(int index, int length)
    {
        CheckIndex(index, length);

        ByteBuf result = Alloc().HeapBuffer(length, MaxCapacity());

        // CLR spans preserve the original array-write extension point without exposing the backing array.
        try
        {
            return result.WriteBytes(_array.AsSpan(index, length));
        }
        catch
        {
            result.Release();
            throw;
        }
    }

    protected override void Deallocate()
    {
        // NOOP
        // CLR GC owns the array; final release drops this buffer's storage reference.
        int capacity = _array.Length;
        _array = Array.Empty<byte>();
        _metric?.AddHeap(-capacity);
    }
}
