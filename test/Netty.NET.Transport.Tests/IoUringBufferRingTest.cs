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
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringBufferRingTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsRegisterBufferRingSupported(), "Buffer ring registration is unavailable.");
    }

    [Fact]
    public void TestRegister()
    {
        LoadJNI();

        // Using cqeSize on purpose NOT a power of 2.
        using var ringBuffer = Native.CreateRingBuffer(8, 15, 0);
        var ringFd = ringBuffer.Fd;
        nint ioUringBufRingAddr = Native.IoUringRegisterBufRing(ringFd, 4, 1, 0);
        Assert.True(ioUringBufRingAddr > 0, $"Expected a positive buffer ring address, got {ioUringBufRingAddr}.");

        int freeRes = Native.IoUringUnRegisterBufRing(ringFd, ioUringBufRingAddr, 4, 1);
        Assert.Equal(0, freeRes);

        // Let io_uring determine the actual capacity.
        Assert.Equal(16, ringBuffer.IoUringCompletionQueue().RingCapacity);
    }

    [Fact]
    public void TestUseBufferClampsReadLargerThanEntryCapacity()
    {
        LoadJNI();

        // The bundle total spans more than one entry. Leave the remainder for the next bid.
        const int entrySize = 8;
        const short entries = 4;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, 2, entrySize, false);

        try
        {
            bufferRing.Initialize();
            int bundleTotal = entrySize * 2 + 1;
            ByteBuf buffer = bufferRing.UseBuffer(0, bundleTotal, true);

            try
            {
                Assert.Equal(entrySize, buffer.ReadableBytes());
            }
            finally
            {
                buffer.Release();
            }
        }
        finally
        {
            bufferRing.Close();
        }
    }

    [Fact]
    public void TestNextBidWrapsCorrectlyWithNonPowerOfTwoAllocatedBuffers()
    {
        LoadJNI();

        // Growth by batches of four can leave 12 buffers posted, so a bitmask cannot wrap the id.
        const short entries = 16;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, 4, 64, false);

        try
        {
            bufferRing.Initialize();
            Assert.Equal(4, bufferRing.AllocatedBuffers());

            Assert.Equal((short)4, bufferRing.NextBid(3, 12));
            Assert.Equal((short)0, bufferRing.NextBid(11, 12));
        }
        finally
        {
            bufferRing.Close();
        }
    }

    [Fact]
    public void TestNextBidUsesAllocatedBuffersSnapshotBeforeRingGrowsMidBundle()
    {
        LoadJNI();

        const short entries = 16;
        const int batchSize = 8;
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        var bufferRing = RegisterBufferRing(ringBuffer, entries, batchSize, 64, true);

        try
        {
            bufferRing.Initialize();
            Assert.Equal(8, bufferRing.AllocatedBuffers());

            // Simulate ENOBUFS. Expansion waits for all posted buffers to be consumed.
            Assert.True(bufferRing.Expand());

            for (short bid = 0; bid < 7; bid++)
            {
                bufferRing.UseBuffer(bid, 1, false).Release();
                Assert.Equal(8, bufferRing.AllocatedBuffers());
            }

            int allocatedBuffersBeforeUseBuffer = bufferRing.AllocatedBuffers();
            Assert.Equal(8, allocatedBuffersBeforeUseBuffer);

            bufferRing.UseBuffer(7, 1, false).Release();
            Assert.Equal(16, bufferRing.AllocatedBuffers());

            // The kernel filled the original eight slots. Slot 8 was never part of this bundle.
            Assert.Equal((short)0, bufferRing.NextBid(7, allocatedBuffersBeforeUseBuffer));
            Assert.Equal((short)8, bufferRing.NextBid(7, bufferRing.AllocatedBuffers()));
        }
        finally
        {
            bufferRing.Close();
        }
    }

    private static IoUringBufferRing RegisterBufferRing(Native.RingBuffer ringBuffer, short entries,
        int batchSize, int entrySize, bool batchAllocation)
    {
        var ringFd = ringBuffer.Fd;
        nint address = Native.IoUringRegisterBufRing(ringFd, entries, 1, 0);
        Assert.SkipUnless(address > 0, $"Expected a positive buffer ring address, got {address}.");

        return new IoUringBufferRing(ringFd, address, entries, batchSize, 1, false,
            new IoUringFixedBufferRingAllocator(entrySize), batchAllocation);
    }
}
