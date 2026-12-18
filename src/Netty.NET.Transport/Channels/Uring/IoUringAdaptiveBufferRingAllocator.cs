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

/// <summary>Adjusts the buffer size based on how much of the allocated buffer was used.</summary>
public sealed class IoUringAdaptiveBufferRingAllocator : AbstractIoUringBufferRingAllocator
{
    public const int DEFAULT_MINIMUM = 1024;
    public const int DEFAULT_INITIAL = 4096;
    public const int DEFAULT_MAXIMUM = 65536;

    private readonly AdaptiveCalculator _calculator;

    public IoUringAdaptiveBufferRingAllocator()
        : this(IByteBufAllocator.Default)
    {
    }

    public IoUringAdaptiveBufferRingAllocator(IByteBufAllocator allocator)
        : this(allocator, DEFAULT_MINIMUM, DEFAULT_INITIAL, DEFAULT_MAXIMUM)
    {
    }

    public IoUringAdaptiveBufferRingAllocator(IByteBufAllocator allocator, int minimum, int initial, int maximum)
        : this(allocator, minimum, initial, maximum, false)
    {
    }

    public IoUringAdaptiveBufferRingAllocator(
        IByteBufAllocator allocator, int minimum, int initial, int maximum, bool largeAllocation)
        : base(allocator, largeAllocation)
    {
        _calculator = new AdaptiveCalculator(minimum, initial, maximum);
    }

    protected override int NextBufferSize()
    {
        return _calculator.NextSize();
    }

    public override void LastBytesRead(int attempted, int actual)
    {
        // If we read as much as we asked for we should check if we need to ramp up the size of our next guess.
        // This helps adjust more quickly when large amounts of data is pending and can avoid going back to
        // the selector to check for more data. Going back to the selector can add significant latency for large
        // data transfers.
        if (attempted == actual)
        {
            _calculator.Record(actual);
        }
    }
}
