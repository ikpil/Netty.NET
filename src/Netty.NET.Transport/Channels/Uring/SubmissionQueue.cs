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
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class SubmissionQueue
{
    private static readonly IInternalLogger Logger = InternalLoggerFactory.GetInstance(typeof(SubmissionQueue));
    internal const int SQE_SIZE = 64;
    private const int SQE_OP_CODE_FIELD = 0;
    private const int SQE_FLAGS_FIELD = 1;
    private const int SQE_IOPRIO_FIELD = 2;
    private const int SQE_FD_FIELD = 4;
    private const int SQE_UNION1_FIELD = 8;
    private const int SQE_UNION2_FIELD = 16;
    private const int SQE_LEN_FIELD = 24;
    private const int SQE_UNION3_FIELD = 28;
    private const int SQE_USER_DATA_FIELD = 32;
    private const int SQE_UNION4_FIELD = 40;
    private const int SQE_PERSONALITY_FIELD = 42;
    private const int SQE_UNION5_FIELD = 44;
    private const int SQE_UNION6_FIELD = 48;

    private readonly nint _kHead;
    private readonly nint _kTail;
    private readonly nint _kFlags;
    private readonly nint _submissionQueueArray;
    private readonly int _ringMask;
    private readonly SafeFileHandle _ringFd;
    internal readonly int RingEntries;
    internal int EnterRingFd;
    private int _enterFlags;
    private int _head;
    private int _tail;
    private bool _closed;

    internal SubmissionQueue(nint kHead, nint kTail, int ringMask, int ringEntries, nint kFlags,
        nint submissionQueueArray, SafeFileHandle ringFd)
    {
        _kHead = kHead;
        _kTail = kTail;
        _submissionQueueArray = submissionQueueArray;
        _ringFd = ringFd;
        EnterRingFd = (int)ringFd.DangerousGetHandle();
        RingEntries = ringEntries;
        _kFlags = kFlags;
        _ringMask = ringMask;
        _head = Marshal.ReadInt32(kHead);
        _tail = Marshal.ReadInt32(kTail);
        Thread.MemoryBarrier();
    }

    internal int Flags()
    {
        return _closed ? 0 : Marshal.ReadInt32(_kFlags);
    }

    internal void Close()
    {
        _closed = true;
    }

    private void CheckClosed()
    {
        if (_closed)
        {
            throw new InvalidOperationException();
        }
    }

    internal void TryRegisterRingFd()
    {
        CheckClosed();
        int enterRingFd = Native.IoUringRegisterRingFds(_ringFd);
        int enterFlags;
        if (enterRingFd < 0)
        {
            enterRingFd = (int)_ringFd.DangerousGetHandle();
            enterFlags = 0;
        }
        else
        {
            enterFlags = Native.IORING_ENTER_REGISTERED_RING;
        }

        if (IoUring.IsIoringEnterNoIoWaitEnabled())
        {
            enterFlags |= Native.IORING_ENTER_NO_IOWAIT;
        }

        EnterRingFd = enterRingFd;
        _enterFlags = enterFlags;
    }

    internal long EnqueueSqe(byte opcode, byte flags, short ioPrio, int fd, long union1, long union2, int len,
        int union3, long udata, short union4, short personality, int union5, long union6)
    {
        CheckClosed();
        int pending = _tail - _head;
        if (pending == RingEntries)
        {
            int submitted = Submit();
            if (submitted == 0)
            {
                throw new InvalidOperationException("SQ ring full and no submissions accepted");
            }
        }

        nint sqe = _submissionQueueArray + SqeIndex(_tail++, _ringMask);
        Marshal.WriteByte(sqe, SQE_OP_CODE_FIELD, opcode);
        Marshal.WriteByte(sqe, SQE_FLAGS_FIELD, flags);
        Marshal.WriteInt16(sqe, SQE_IOPRIO_FIELD, ioPrio);
        Marshal.WriteInt32(sqe, SQE_FD_FIELD, fd);
        Marshal.WriteInt64(sqe, SQE_UNION1_FIELD, union1);
        Marshal.WriteInt64(sqe, SQE_UNION2_FIELD, union2);
        Marshal.WriteInt32(sqe, SQE_LEN_FIELD, len);
        Marshal.WriteInt32(sqe, SQE_UNION3_FIELD, union3);
        Marshal.WriteInt64(sqe, SQE_USER_DATA_FIELD, udata);
        Marshal.WriteInt16(sqe, SQE_UNION4_FIELD, union4);
        Marshal.WriteInt16(sqe, SQE_PERSONALITY_FIELD, personality);
        Marshal.WriteInt32(sqe, SQE_UNION5_FIELD, union5);
        Marshal.WriteInt64(sqe, SQE_UNION6_FIELD, union6);

        if (Logger.IsTraceEnabled())
        {
            Logger.Trace("add(ring={}, enterRing:{}): {}(fd={}, len={}, off={}, data={})",
                _ringFd.DangerousGetHandle(), EnterRingFd, Native.OpToStr(opcode), fd, len, union1, udata);
        }

        return udata;
    }

    public override string ToString()
    {
        if (_closed)
        {
            return "SubmissionQueue [closed]";
        }

        int pending = _tail - _head;
        int idx = _head;
        var entries = new string[pending];
        for (int i = 0; i < pending; i++)
        {
            nint sqe = _submissionQueueArray + SqeIndex(idx++, _ringMask);
            string op = Native.OpToStr(Marshal.ReadByte(sqe, SQE_OP_CODE_FIELD));
            entries[i] = FormattableString.Invariant($"{op}(fd={Marshal.ReadInt32(sqe, SQE_FD_FIELD)})");
        }

        return "SubmissionQueue [" + string.Join(", ", entries) + "]";
    }

    private static int SqeIndex(int tail, int ringMask)
    {
        return (tail & ringMask) * SQE_SIZE;
    }

    internal long AddNop(byte flags, long udata)
    {
        return AddNop(flags, 0, udata);
    }

    internal long AddNop(byte flags, int nopFlags, long udata)
    {
        return EnqueueSqe(Native.IORING_OP_NOP, flags, 0, -1, 0, 0, 0, nopFlags, udata, 0, 0, 0, 0);
    }

    internal long AddTimeout(long timeoutMemoryAddress, long udata)
    {
        return EnqueueSqe(Native.IORING_OP_TIMEOUT, 0, 0, -1, 1, timeoutMemoryAddress, 1, 0, udata, 0, 0, 0, 0);
    }

    internal long AddLinkTimeout(long timeoutMemoryAddress, long extraData)
    {
        return EnqueueSqe(Native.IORING_OP_LINK_TIMEOUT, 0, 0, -1, 0, timeoutMemoryAddress, 1, 0, extraData, 0, 0, 0, 0);
    }

    internal long AddCancel(long sqeToCancel, long udata)
    {
        return EnqueueSqe(Native.IORING_OP_ASYNC_CANCEL, 0, 0, -1, 0, sqeToCancel, 0, 0, udata, 0, 0, 0, 0);
    }

    internal long AddEventFdRead(int fd, long bufferAddress, int pos, int limit, long udata)
    {
        return EnqueueSqe(Native.IORING_OP_READ, 0, 0, fd, 0, bufferAddress + pos, limit - pos, 0, udata, 0, 0, 0, 0);
    }

    internal int Submit()
    {
        CheckClosed();
        int submit = _tail - _head;
        return submit > 0 ? Submit(submit, 0, 0) : 0;
    }

    internal int SubmitAndGet()
    {
        return SubmitAndGet0(1);
    }

    internal int SubmitAndGetNow()
    {
        return SubmitAndGet0(0);
    }

    private int SubmitAndGet0(int minComplete)
    {
        CheckClosed();
        int submit = _tail - _head;
        if (submit > 0)
        {
            return Submit(submit, minComplete, Native.IORING_ENTER_GETEVENTS);
        }

        int ret = IoUringEnter(0, minComplete, Native.IORING_ENTER_GETEVENTS);
        if (ret < 0)
        {
            throw new IOException("io_uring_enter failed", new Win32Exception(-ret));
        }

        return ret;
    }

    private int Submit(int toSubmit, int minComplete, int flags)
    {
        // Publish all SQEs before updating the kernel tail, then acquire the consumed head.
        Thread.MemoryBarrier();
        Marshal.WriteInt32(_kTail, _tail);
        int ret = IoUringEnter(toSubmit, minComplete, flags);
        _head = Marshal.ReadInt32(_kHead);
        Thread.MemoryBarrier();

        if (ret < 0)
        {
            throw new IOException("io_uring_enter failed", new Win32Exception(-ret));
        }

        return ret;
    }

    private int IoUringEnter(int toSubmit, int minComplete, int flags)
    {
        int f = _enterFlags | flags;
        if (IoUring.IsSetupSubmitAllSupported())
        {
            return IoUringEnter0(toSubmit, minComplete, f);
        }

        int submitted = 0;
        for (;;)
        {
            int ret = IoUringEnter0(toSubmit, minComplete, f);
            if (ret < 0)
            {
                return ret;
            }

            submitted += ret;
            if (ret == toSubmit)
            {
                return submitted;
            }

            if (Logger.IsTraceEnabled())
            {
                Logger.Trace("Not all submissions succeeded. Only {} of {} SQEs were submitted.", ret, toSubmit);
            }

            toSubmit -= ret;
        }
    }

    private int IoUringEnter0(int toSubmit, int minComplete, int flags)
    {
        if (Logger.IsTraceEnabled())
        {
            Logger.Trace("io_uring_enter(ring={}, enterRing={}, toSubmit={}, minComplete={}, flags={}): {}",
                _ringFd.DangerousGetHandle(), EnterRingFd, toSubmit, minComplete, flags, ToString());
        }

        return Native.IoUringEnter(EnterRingFd, toSubmit, minComplete, flags);
    }

    internal int Count()
    {
        return _tail - _head;
    }

    internal int Remaining()
    {
        return RingEntries - Count();
    }
}
