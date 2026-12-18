/*
 * Copyright 2025 The Netty Project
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
using System.Numerics;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringBufferRingConfig
{
    private readonly short _bufferGroupId;
    private readonly short _bufferRingSize;
    private readonly int _batchSize;
    private readonly bool _incremental;
    private readonly IIoUringBufferRingAllocator _allocator;
    private readonly bool _batchAllocation;

    private IoUringBufferRingConfig(short bgId, short bufferRingSize, int batchSize, bool incremental,
        IIoUringBufferRingAllocator allocator, bool batchAllocation)
    {
        _bufferGroupId = (short)ObjectUtil.CheckPositiveOrZero(bgId, nameof(bgId));
        _bufferRingSize = CheckBufferRingSize(bufferRingSize);
        _batchSize = MathUtil.FindNextPositivePowerOfTwo(
            ObjectUtil.CheckInRange(batchSize, 1, bufferRingSize, nameof(batchSize)));

        if (incremental && !IoUring.IsRegisterBufferRingIncSupported())
        {
            throw new ArgumentException("Incremental buffer ring is not supported");
        }

        _incremental = incremental;
        _allocator = ObjectUtil.CheckNotNull(allocator, nameof(allocator));
        _batchAllocation = batchAllocation;
    }

    public short BufferGroupId()
    {
        return _bufferGroupId;
    }

    public short BufferRingSize()
    {
        return _bufferRingSize;
    }

    public int BatchSize()
    {
        return _batchSize;
    }

    public bool IsIncremental()
    {
        return _incremental;
    }

    public IIoUringBufferRingAllocator Allocator()
    {
        return _allocator;
    }

    public bool IsBatchAllocation()
    {
        return _batchAllocation;
    }

    private static short CheckBufferRingSize(short bufferRingSize)
    {
        if (bufferRingSize < 1)
        {
            throw new ArgumentException($"bufferRingSize: {bufferRingSize} (expected: > 0)");
        }

        if (!BitOperations.IsPow2((int)bufferRingSize))
        {
            throw new ArgumentException($"bufferRingSize: {bufferRingSize} (expected: power of 2)");
        }

        return bufferRingSize;
    }

    public override bool Equals(object obj)
    {
        return obj is IoUringBufferRingConfig other && _bufferGroupId == other._bufferGroupId;
    }

    public override int GetHashCode()
    {
        return _bufferGroupId;
    }

    public static Builder NewBuilder()
    {
        return new Builder();
    }

    public sealed class Builder
    {
        private short _bufferGroupId = -1;
        private short _bufferRingSize = -1;
        private int _batchSize = -1;
        private bool _incremental = IoUring.IsRegisterBufferRingIncSupported();
        private IIoUringBufferRingAllocator _allocator;
        private bool _batchAllocation;

        public Builder BufferGroupId(short bufferGroupId)
        {
            _bufferGroupId = bufferGroupId;
            return this;
        }

        public Builder BufferRingSize(short bufferRingSize)
        {
            _bufferRingSize = bufferRingSize;
            return this;
        }

        public Builder BatchSize(int batchSize)
        {
            _batchSize = batchSize;
            return this;
        }

        public Builder Incremental(bool incremental)
        {
            _incremental = incremental;
            return this;
        }

        public Builder Allocator(IIoUringBufferRingAllocator allocator)
        {
            _allocator = allocator;
            return this;
        }

        public Builder BatchAllocation(bool batchAllocation)
        {
            _batchAllocation = batchAllocation;
            return this;
        }

        public IoUringBufferRingConfig Build()
        {
            return new IoUringBufferRingConfig(_bufferGroupId, _bufferRingSize, _batchSize,
                _incremental, _allocator, _batchAllocation);
        }
    }
}
