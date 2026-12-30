/*
 * Copyright 2026 The Netty Project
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

public class IoUringIoOpsTest
{
    private const long OVERFLOW_DATA = 0x1_0000L + 5;
    private const long SHORT_RANGE_DATA = 100L;

    [Fact]
    public void SendZcKeepsUserDataOutsideShortRange()
    {
        IoUringIoOps ops = IoUringIoOps.NewSendZc(1, 0xdeadbeefL, 128, 0, OVERFLOW_DATA, 0);

        Assert.Equal(Native.IORING_OP_SEND_ZC, ops.Opcode());
        Assert.Equal(OVERFLOW_DATA, ops.UserData());
    }

    [Fact]
    public void SendmsgZcKeepsUserDataOutsideShortRange()
    {
        IoUringIoOps ops = IoUringIoOps.NewSendmsgZc(1, 0, 0, 0xdeadbeefL, OVERFLOW_DATA);

        Assert.Equal(Native.IORING_OP_SENDMSG_ZC, ops.Opcode());
        Assert.Equal(OVERFLOW_DATA, ops.UserData());
    }

    [Fact]
    public void ZeroCopyOpsKeepUserDataInsideShortRange()
    {
        IoUringIoOps sendZc = IoUringIoOps.NewSendZc(1, 0xdeadbeefL, 128, 0, SHORT_RANGE_DATA, 0);
        Assert.Equal(SHORT_RANGE_DATA, sendZc.UserData());

        IoUringIoOps sendmsgZc = IoUringIoOps.NewSendmsgZc(1, 0, 0, 0xdeadbeefL, SHORT_RANGE_DATA);
        Assert.Equal(SHORT_RANGE_DATA, sendmsgZc.UserData());
    }
}
