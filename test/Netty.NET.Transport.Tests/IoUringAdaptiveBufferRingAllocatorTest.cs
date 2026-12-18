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
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringAdaptiveBufferRingAllocatorTest
{
    [Fact]
    public void RampUpWhenLargeDataPending()
    {
        var allocator = new IoUringAdaptiveBufferRingAllocator(
            UnpooledByteBufAllocator.Default, 64, 512, 1024 * 1024 * 10);

        // Simulate that there is always more data when we attempt to read so we should always ramp up.
        AllocReadExpected(allocator, 512);
        AllocReadExpected(allocator, 8192);
        AllocReadExpected(allocator, 131072);
        AllocReadExpected(allocator, 2097152);
    }

    [Fact]
    public void LastPartialReadDoesNotRampDown()
    {
        var allocator = new IoUringAdaptiveBufferRingAllocator(
            UnpooledByteBufAllocator.Default, 64, 512, 1024 * 1024 * 10);
        AllocReadExpected(allocator, 512);

        // Simulate there is just 1 byte remaining which is unread. However the total bytes in the current read cycle
        // means that we should stay at the current step for the next ready cycle.
        AllocRead(allocator, 8192, 1);
    }

    [Fact]
    public void LastPartialReadCanRampUp()
    {
        var allocator = new IoUringAdaptiveBufferRingAllocator(
            UnpooledByteBufAllocator.Default, 64, 512, 1024 * 1024 * 10);
        AllocReadExpected(allocator, 512);

        // We simulate there is just 1 less byte than we try to read, but because of the adaptive steps the total amount
        // of bytes read for this read cycle steps up to prepare for the next read cycle.
        AllocRead(allocator, 8192, 8191);
    }

    [Fact]
    public void DoesNotExceedMaximum()
    {
        var allocator = new IoUringAdaptiveBufferRingAllocator(
            UnpooledByteBufAllocator.Default, 64, 9000, 9000);
        AllocReadExpected(allocator, 8192);
    }

    [Fact]
    public void DoesSetCorrectMinBounds()
    {
        var allocator = new IoUringAdaptiveBufferRingAllocator(
            UnpooledByteBufAllocator.Default, 81, 95, 95);
        AllocReadExpected(allocator, 81);
    }

    [Fact]
    public void ThrowsIfInitialIsBiggerThenMaximum()
    {
        Assert.Throws<ArgumentException>(
            () => new IoUringAdaptiveBufferRingAllocator(UnpooledByteBufAllocator.Default, 64, 4096, 1024));
    }

    [Fact]
    public void ThrowsIfInitialIsSmallerThenMinimum()
    {
        Assert.Throws<ArgumentException>(
            () => new IoUringAdaptiveBufferRingAllocator(UnpooledByteBufAllocator.Default, 512, 64, 1024));
    }

    [Fact]
    public void ThrowsIfMinimumIsBiggerThenMaximum()
    {
        Assert.Throws<ArgumentException>(
            () => new IoUringAdaptiveBufferRingAllocator(UnpooledByteBufAllocator.Default, 2048, 64, 1024));
    }

    private static void AllocReadExpected(IoUringAdaptiveBufferRingAllocator allocator, int expectedSize)
    {
        AllocRead(allocator, expectedSize, expectedSize);
    }

    private static void AllocRead(IoUringAdaptiveBufferRingAllocator allocator, int expectedBufferSize, int lastRead)
    {
        ByteBuf buf = allocator.Allocate();
        Assert.Equal(expectedBufferSize, buf.Capacity());
        allocator.LastBytesRead(expectedBufferSize, lastRead);
        buf.Release();
    }
}
