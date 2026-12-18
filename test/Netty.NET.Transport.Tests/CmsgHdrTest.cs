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

using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class CmsgHdrTest
{

    // sizeof(int) is 4 on every Linux architecture io_uring supports.
    private const int SIZEOF_INT = 4;
    // CMSG_LEN(sizeof(int)) on 64-bit Linux: CMSG_ALIGN(sizeof(struct cmsghdr)) [16] + sizeof(int) [4].
    private const int CMSG_LEN_FOR_FD_64BIT = 20;
    // CMSG_LEN(sizeof(int)) on 32-bit Linux: CMSG_ALIGN(sizeof(struct cmsghdr)) [12] + sizeof(int) [4].
    private const int CMSG_LEN_FOR_FD_32BIT = 16;

    [Fact]
    public void SingleFdIsAccepted()
    {
        Assert.Equal(1, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
        Assert.Equal(1, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_32BIT, CMSG_LEN_FOR_FD_32BIT, SIZEOF_INT));
    }

    [Fact]
    public void TwoFdsPackedIntoBufferSizedForOneAreDetected()
    {
        // This is the crux of the vulnerability: on 64-bit Linux CMSG_SPACE(sizeof(int)) (the buffer Netty
        // allocates) and CMSG_SPACE(2 * sizeof(int)) are both 24 bytes because of 8-byte alignment, so a peer
        // can pack 2 fds into the same space without the kernel ever setting MSG_CTRUNC. cmsg_len for that
        // 2-fd message is CMSG_LEN_FOR_FD + sizeof(int) == 24.
        Assert.Equal(2, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT + 4, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
    }

    [Fact]
    public void ManyFdsPackedIntoOneCmsgAreDetected()
    {
        Assert.Equal(5, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT + 4 * 4, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
    }

    [Fact]
    public void CmsgLenSmallerThanOneFdIsTruncated()
    {
        Assert.Equal(-1, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT - 1, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
        Assert.Equal(-1, CmsgHdr.NumFds(0, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
    }

    [Fact]
    public void CmsgLenNotAWholeNumberOfFdsIsMalformed()
    {
        Assert.Equal(-1, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT + 1, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
        Assert.Equal(-1, CmsgHdr.NumFds(CMSG_LEN_FOR_FD_64BIT + 3, CMSG_LEN_FOR_FD_64BIT, SIZEOF_INT));
    }

    [Fact]
    public void TruncatedMessageWithDeliveredFdsClosesThem()
    {
        // MSG_CTRUNC does not mean no fd was delivered, so the delivered one needs to be closed.
        Assert.Equal(1, CmsgHdr.NumFdsToClose(1, true));
        Assert.Equal(2, CmsgHdr.NumFdsToClose(2, true));
    }

    [Fact]
    public void TruncatedMessageWithoutDeliveredFdsClosesNothing()
    {
        Assert.Equal(0, CmsgHdr.NumFdsToClose(-1, true));
        Assert.Equal(0, CmsgHdr.NumFdsToClose(0, true));
    }

    [Fact]
    public void MultipleFdsAreAllClosedEvenIfNotTruncated()
    {
        Assert.Equal(2, CmsgHdr.NumFdsToClose(2, false));
        Assert.Equal(5, CmsgHdr.NumFdsToClose(5, false));
    }

    [Fact]
    public void SingleFdInNonTruncatedMessageIsNotClosed()
    {
        Assert.Equal(0, CmsgHdr.NumFdsToClose(1, false));
        Assert.Equal(0, CmsgHdr.NumFdsToClose(-1, false));
    }
}
