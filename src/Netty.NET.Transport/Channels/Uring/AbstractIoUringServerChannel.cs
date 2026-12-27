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
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Netty.NET.Transport.Channels.Uring;

internal abstract class AbstractIoUringServerChannel : AbstractIoUringChannel, IServerChannel
{
    protected AbstractIoUringServerChannel(Socket socket) : base(null, socket, false)
    {
    }

    protected abstract IChannel NewChildChannel(int fd);

    protected override Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }

    protected override object FilterOutboundMessage(object msg)
    {
        throw new NotSupportedException();
    }

    protected override bool IsPollInFirst()
    {
        return false;
    }

    protected override bool SocketIsEmpty(int flags)
    {
        return IoUring.IsAcceptNoWaitSupported() && IoUring.IsCqeFSockNonEmptySupported() &&
            (flags & Native.IORING_CQE_F_SOCK_NONEMPTY) == 0;
    }

    protected override byte ReadOp => Native.IORING_OP_ACCEPT;

    protected override bool IsReadMultishot => IoUring.IsAcceptMultishotEnabled();

    protected override long ScheduleRead0(bool first, bool socketIsEmpty)
    {
        RecvBufAllocHandle().AttemptedBytesRead(1);
        short ioPrio = 0;
        if (IoUring.IsAcceptMultishotEnabled())
        {
            ioPrio = Native.IORING_ACCEPT_MULTISHOT;
        }
        else if (IoUring.IsAcceptNoWaitSupported())
        {
            ioPrio = !first ? Native.IORING_ACCEPT_DONTWAIT :
                socketIsEmpty ? Native.IORING_ACCEPT_POLL_FIRST : (short)0;
        }

        // Socket(SafeSocketHandle) obtains the peer address from the accepted fd.
        return Registration.Submit(IoUringIoOps.NewAccept(Fd(), 0, 0, ioPrio, 0, 0, NextOpsId()));
    }

    protected override void ReadComplete0(int result, int flags, short data, bool rearm)
    {
        if (result == Native.ERRNO_ECANCELED_NEGATIVE)
        {
            return;
        }

        if (Closing || Registration == null)
        {
            if (result >= 0)
            {
                new SafeSocketHandle(result, true).Dispose();
            }

            return;
        }

        var alloc = RecvBufAllocHandle();
        alloc.LastBytesRead(result);
        if (result < 0)
        {
            FinishRead();
            // Linux EWOULDBLOCK and EAGAIN have the same value.
            if (result != Native.ERRNO_EAGAIN_NEGATIVE)
            {
                Pipeline().FireExceptionCaught(IoError("accept", result));
            }

            return;
        }

        alloc.IncMessagesRead(1);
        try
        {
            Pipeline().FireChannelRead(NewChildChannel(result));
            if (ContinueReading() && !SocketIsEmpty(flags))
            {
                if (rearm)
                {
                    ScheduleRead(false);
                }
            }
            else
            {
                FinishRead();
            }
        }
        catch (Exception cause)
        {
            FinishRead();
            Pipeline().FireExceptionCaught(cause);
        }
    }
}
