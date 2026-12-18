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
using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Uring;

/// <summary>Supports allocating the entire buffer ring at once and slicing it into buffers.</summary>
public abstract class AbstractIoUringBufferRingAllocator : IIoUringBufferRingAllocator
{
    private readonly IByteBufAllocator _allocator;
    private readonly bool _largeAllocation;

    protected AbstractIoUringBufferRingAllocator(IByteBufAllocator allocator, bool largeAllocation)
    {
        _allocator = allocator ?? throw new ArgumentNullException(nameof(allocator));
        _largeAllocation = largeAllocation;
    }

    public void AllocateBatch(Action<ByteBuf> consumer, int number)
    {
        if (_largeAllocation)
        {
            int bufferSize = NextBufferSize();
            ByteBuf buffer = _allocator.DirectBuffer(NextBufferSize() * number);

            try
            {
                for (int i = 0; i < number; i++)
                {
                    consumer(buffer.RetainedSlice(i * bufferSize, bufferSize).SetIndex(0, 0));
                }
            }
            finally
            {
                buffer.Release();
            }
        }
        else
        {
            IIoUringBufferRingAllocator.AllocateBatch(this, consumer, number);
        }
    }

    public ByteBuf Allocate()
    {
        return _allocator.DirectBuffer(NextBufferSize());
    }

    public virtual void LastBytesRead(int attempted, int actual)
    {
        // NOOP.
    }

    protected abstract int NextBufferSize();
}
