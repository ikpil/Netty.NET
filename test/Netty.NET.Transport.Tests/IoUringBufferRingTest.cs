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
        Assert.Equal(16, ringBuffer.CompletionQueueCapacity);
    }
}
