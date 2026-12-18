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
    public void SqeFullTest()
    {
        LoadJNI();
        using var ringBuffer = Native.CreateRingBuffer(8, Native.IORING_SETUP_R_DISABLED);
        ringBuffer.Enable();
        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        CompletionQueue completionQueue = ringBuffer.IoUringCompletionQueue();

        Assert.NotNull(ringBuffer);
        Assert.NotNull(submissionQueue);
        Assert.NotNull(completionQueue);

        int counter = 0;
        while (submissionQueue.Remaining() > 0)
        {
            Assert.NotEqual(0, submissionQueue.AddNop(0, 1));
            counter++;
        }

        Assert.Equal(8, counter);
        Assert.Equal(8, submissionQueue.Count());
        Assert.NotEqual(0, submissionQueue.AddNop(0, 1));
        Assert.Equal(1, submissionQueue.Count());
        submissionQueue.SubmitAndGet();
        Assert.Equal(9, completionQueue.Count());
    }

    [Fact]
    public void UseAfterClose()
    {
        LoadJNI();
        using var ringBuffer = Native.CreateRingBuffer(8, Native.IORING_SETUP_R_DISABLED);
        ringBuffer.Enable();
        ringBuffer.Close();

        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        CompletionQueue completionQueue = ringBuffer.IoUringCompletionQueue();

        Assert.NotNull(ringBuffer);
        Assert.NotNull(submissionQueue);
        Assert.NotNull(completionQueue);

        Assert.Throws<InvalidOperationException>(() => submissionQueue.AddNop(0, 1));
        Assert.Throws<InvalidOperationException>(submissionQueue.TryRegisterRingFd);
        Assert.Throws<InvalidOperationException>(() => submissionQueue.Submit());
        Assert.Throws<InvalidOperationException>(() => submissionQueue.SubmitAndGet());

        Assert.Equal(0, completionQueue.Count());
        Assert.False(completionQueue.HasCompletions());
        Assert.Equal(0, completionQueue.Process((res, flags, data, cqeExtraData) =>
        {
            Assert.Fail("Should not be called");
            return true;
        }));

        Assert.NotNull(submissionQueue.ToString());
        Assert.NotNull(completionQueue.ToString());
    }

    [Fact]
    public void TestSetUpCqSize()
    {
        LoadJNI();
        Assert.SkipWhen(SetUpCQSizeUnavailable(), "CQ size configuration is unavailable.");

        const int cqSize = 8;
        using var ringBuffer = Native.CreateRingBuffer(
            2, cqSize, Native.IORING_SETUP_CQSIZE | Native.IORING_SETUP_R_DISABLED);
        Assert.NotNull(ringBuffer);
        ringBuffer.Enable();
        Assert.Equal(cqSize, ringBuffer.IoUringCompletionQueue().RingEntries);

        int count = cqSize;
        while (count > 0)
        {
            Assert.NotEqual(0, ringBuffer.IoUringSubmissionQueue().AddNop(0, 1));
            count--;
            if (ringBuffer.IoUringSubmissionQueue().Remaining() == 0)
            {
                ringBuffer.IoUringSubmissionQueue().SubmitAndGet();
            }
        }

        ringBuffer.IoUringSubmissionQueue().Submit();
        Assert.Equal(cqSize, ringBuffer.IoUringCompletionQueue().Count());
    }

    [Fact]
    public void TestCqOverflow()
    {
        LoadJNI();
        Assert.SkipWhen(SetUpCQSizeUnavailable(), "CQ size configuration is unavailable.");

        const int cqSize = 2;
        using var ringBuffer = Native.CreateRingBuffer(
            2, cqSize, Native.IORING_SETUP_CQSIZE | Native.IORING_SETUP_R_DISABLED);
        Assert.NotNull(ringBuffer);
        ringBuffer.Enable();
        Assert.NotEqual(0u, ringBuffer.Features & Native.IORING_FEAT_NODROP);

        CompletionQueue completionQueue = ringBuffer.IoUringCompletionQueue();
        Assert.Equal(cqSize, completionQueue.RingEntries);

        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        Assert.NotEqual(0, submissionQueue.AddNop(0, 1));
        Assert.NotEqual(0, submissionQueue.AddNop(0, 1));
        submissionQueue.SubmitAndGet();
        Assert.Equal(0, submissionQueue.Flags() & Native.IORING_SQ_CQ_OVERFLOW);

        Assert.NotEqual(0, submissionQueue.AddNop(0, 1));
        submissionQueue.SubmitAndGet();
        Assert.NotEqual(0, ringBuffer.IoUringSubmissionQueue().Flags() & Native.IORING_SQ_CQ_OVERFLOW);

        // The completion queue should have only had space for two events.
        int processed = (int)(completionQueue.Process((res, flags, udata, extraCqeData) => true) >>> 32);
        Assert.Equal(2, processed);

        // Submit again to flush the event that overflowed.
        submissionQueue.SubmitAndGetNow();
        processed = (int)(completionQueue.Process((res, flags, udata, extraCqeData) => true) >>> 32);
        Assert.Equal(1, processed);
        Assert.Equal(0, submissionQueue.Flags() & Native.IORING_SQ_CQ_OVERFLOW);
    }

    private static bool SetUpCQSizeUnavailable()
    {
        return !IoUring.IsSetupCqeSizeSupported();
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

    public enum CqeSize : uint
    {
        Normal = 0,
        Large = Native.IORING_SETUP_CQE32,
        Mixed = Native.IORING_SETUP_CQE_MIXED
    }

    [Theory]
    [InlineData(CqeSize.Normal)]
    [InlineData(CqeSize.Large)]
    [InlineData(CqeSize.Mixed)]
    public void TestCqe(CqeSize cqeSize)
    {
        LoadJNI();
        Assert.SkipUnless(Native.IoUringSetupSupportsFlags((uint)cqeSize), $"Unsupported CQE size: {cqeSize}");

        using var ringBuffer = Native.CreateRingBuffer(8, (uint)cqeSize | Native.IORING_SETUP_R_DISABLED);
        ringBuffer.Enable();
        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        CompletionQueue completionQueue = ringBuffer.IoUringCompletionQueue();

        Assert.NotNull(ringBuffer);
        Assert.NotNull(submissionQueue);
        Assert.NotNull(completionQueue);

        long result = cqeSize == CqeSize.Mixed
            ? submissionQueue.AddNop(0, Native.IORING_NOP_CQE32, 1)
            : submissionQueue.AddNop(0, 1);
        Assert.NotEqual(0, result);
        Assert.NotEqual(0, submissionQueue.AddNop(0, 1));

        Assert.Equal(2, submissionQueue.SubmitAndGet());
        Assert.Equal(cqeSize == CqeSize.Mixed ? 3 : 2, completionQueue.Count());

        bool first = true;
        long packed = completionQueue.Process((res, flags, udata, extraCqeData) =>
        {
            Assert.Equal(0, res);
            Assert.Equal(cqeSize == CqeSize.Mixed && first ? Native.IORING_CQE_F_32 : 0, flags);
            Assert.Equal(1, udata);
            if (cqeSize == CqeSize.Large || (cqeSize == CqeSize.Mixed && first))
            {
                Assert.NotNull(extraCqeData);
                Assert.Equal(0, extraCqeData.Position);
                Assert.Equal(16, extraCqeData.Length);
            }
            else
            {
                Assert.Null(extraCqeData);
            }

            first = false;
            return true;
        });

        Assert.Equal(2, (int)(packed >>> 32));
        Assert.False(completionQueue.HasCompletions());
    }

    [Fact]
    public void TestMixedCqe()
    {
        LoadJNI();
        Assert.SkipUnless(Native.IoUringSetupSupportsFlags((uint)CqeSize.Mixed), "Mixed CQEs are unavailable.");

        using var ringBuffer = Native.CreateRingBuffer(8, (uint)CqeSize.Mixed | Native.IORING_SETUP_R_DISABLED);
        ringBuffer.Enable();
        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        CompletionQueue completionQueue = ringBuffer.IoUringCompletionQueue();

        Assert.NotNull(ringBuffer);
        Assert.NotNull(submissionQueue);
        Assert.NotNull(completionQueue);

        // Loop until the ring wraps and the kernel inserts filler completions.
        for (int i = 0; i < 10; i++)
        {
            int remaining = submissionQueue.Remaining();
            int added = 0;

            while (--remaining > 0)
            {
                Assert.NotEqual(0, submissionQueue.AddNop(
                    0, remaining % 2 != 0 ? Native.IORING_NOP_CQE32 : 0, remaining));
                added++;
            }

            Assert.Equal(added, submissionQueue.SubmitAndGet());
            long packed = completionQueue.Process((res, flags, udata, extraCqeData) =>
            {
                Assert.Equal(0, res);
                Assert.Equal(0, flags & Native.IORING_CQE_F_SKIP);
                if (udata % 2 != 0)
                {
                    Assert.Equal(Native.IORING_CQE_F_32, flags);
                    Assert.NotNull(extraCqeData);
                    Assert.Equal(0, extraCqeData.Position);
                    Assert.Equal(16, extraCqeData.Length);
                }
                else
                {
                    Assert.Equal(0, flags);
                    Assert.Null(extraCqeData);
                }

                return true;
            });

            Assert.Equal(7, (int)(packed >>> 32));
            Assert.False(completionQueue.HasCompletions());
        }
    }

    [Fact]
    public void TestGetOp()
    {
        LoadJNI();
        using var ringBuffer = Native.CreateRingBuffer(8, 0);
        SubmissionQueue submissionQueue = ringBuffer.IoUringSubmissionQueue();
        submissionQueue.AddEventFdRead(10, 0L, 0, 8, 1);
        string expect = "SubmissionQueue [READ(fd=10)]";
        Assert.Equal(expect, submissionQueue.ToString());
    }
}
