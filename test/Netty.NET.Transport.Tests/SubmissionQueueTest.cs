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
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class SubmissionQueueTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public void TestIoUringProbeSupported()
    {
        LoadJNI();

        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        IoUringProbe ioUringProbe = Native.IoUringProbe(ringBuffer.Fd);
        Assert.NotNull(ioUringProbe);
        Assert.NotEqual(0, ioUringProbe.LastOp);
        Assert.NotEqual(0, ioUringProbe.OpsLen);
        Assert.NotNull(ioUringProbe.Ops);
        Assert.False(Native.IoUringProbe(ioUringProbe, new[] { int.MaxValue }));
        Assert.Null(Record.Exception(() => Native.CheckAllIOSupported(ioUringProbe)));

        // Mark READ as unsupported in this probe.
        ioUringProbe.Ops[Native.IORING_OP_READ] = new IoUringProbeOp(Native.IORING_OP_READ, 0);
        Assert.False(Native.IoUringProbe(ioUringProbe, new int[] { Native.IORING_OP_READ }));
        Assert.Throws<NotSupportedException>(() => Native.CheckAllIOSupported(ioUringProbe));
    }
}
