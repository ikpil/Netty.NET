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

using Netty.NET.Buffer;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringFixedBufferRingAllocator : AbstractIoUringBufferRingAllocator
{
    private readonly int _bufferSize;

    public IoUringFixedBufferRingAllocator(IByteBufAllocator allocator, bool largeAllocation, int bufferSize)
        : base(allocator, largeAllocation)
    {
        _bufferSize = ObjectUtil.CheckPositive(bufferSize, nameof(bufferSize));
    }

    public IoUringFixedBufferRingAllocator(IByteBufAllocator allocator, int bufferSize)
        : this(allocator, false, bufferSize)
    {
    }

    public IoUringFixedBufferRingAllocator(int bufferSize)
        : this(IByteBufAllocator.Default, bufferSize)
    {
    }

    protected override int NextBufferSize()
    {
        return _bufferSize;
    }
}
