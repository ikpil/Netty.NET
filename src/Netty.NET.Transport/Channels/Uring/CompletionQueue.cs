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
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class CompletionQueue
{
    private const int CQE_USER_DATA_FIELD = 0;
    private const int CQE_RES_FIELD = 8;
    private const int CQE_FLAGS_FIELD = 12;

    private readonly nint _kHead;
    private readonly nint _kTail;
    private readonly nint _kFlags;
    private readonly nint _completionQueueArray;
    private readonly UnmanagedMemoryStream[] _extraCqeData;
    private readonly int _cqeLength;
    private readonly int _ringMask;
    private int _ringHead;
    private bool _closed;
    internal readonly int RingCapacity;
    internal readonly int RingEntries;

    internal CompletionQueue(nint kHead, nint kTail, int ringMask, int ringEntries, nint kFlags,
        nint completionQueueArray, int ringCapacity, int cqeLength, bool extraCqeDataNeeded)
    {
        _kHead = kHead;
        _kTail = kTail;
        _completionQueueArray = completionQueueArray;
        RingCapacity = ringCapacity;
        _cqeLength = cqeLength;
        RingEntries = ringEntries;
        _kFlags = kFlags;
        _ringMask = ringMask;
        _ringHead = Marshal.ReadInt32(kHead);
        Thread.MemoryBarrier();

        if (extraCqeDataNeeded)
        {
            // Pre-slice the mapped queue so callbacks cannot read beyond an individual extra CQE.
            var storage = new QueueMemory(completionQueueArray, checked(ringEntries * cqeLength));
            _extraCqeData = new UnmanagedMemoryStream[ringEntries];
            for (int i = 0; i < ringEntries; i++)
            {
                _extraCqeData[i] = new UnmanagedMemoryStream(storage, i * cqeLength, Native.CQE_SIZE);
            }
        }
    }

    // RingBuffer owns the mapping and closes all views before unmapping it.
    private sealed class QueueMemory : SafeBuffer
    {
        internal QueueMemory(nint address, int length) : base(false)
        {
            SetHandle(address);
            Initialize((ulong)length);
        }

        protected override bool ReleaseHandle()
        {
            return true;
        }
    }

    internal void Close()
    {
        _closed = true;
        if (_extraCqeData != null)
        {
            foreach (UnmanagedMemoryStream view in _extraCqeData)
            {
                view.Dispose();
            }
        }
    }

    internal int Flags()
    {
        return _closed ? 0 : Marshal.ReadInt32(_kFlags);
    }

    private int ReadTail()
    {
        int tail = Marshal.ReadInt32(_kTail);
        Thread.MemoryBarrier();
        return tail;
    }

    internal bool HasCompletions()
    {
        return !_closed && _ringHead != ReadTail();
    }

    internal int Count()
    {
        return _closed ? 0 : ReadTail() - _ringHead;
    }

    internal delegate bool CompletionCallback(int res, int flags, long udata, UnmanagedMemoryStream extraCqeData);

    internal long Process(CompletionCallback callback)
    {
        if (_closed)
        {
            return 0;
        }

        int tail = ReadTail();
        try
        {
            int total = 0;
            int realIo = 0;
            while (_ringHead != tail)
            {
                int cqeIdx = CqeIdx(_ringHead, _ringMask);
                nint cqe = _completionQueueArray + cqeIdx * _cqeLength;
                long udata = Marshal.ReadInt64(cqe, CQE_USER_DATA_FIELD);
                int res = Marshal.ReadInt32(cqe, CQE_RES_FIELD);
                int flags = Marshal.ReadInt32(cqe, CQE_FLAGS_FIELD);
                _ringHead++;

                UnmanagedMemoryStream extraCqeData = null;
                if ((flags & Native.IORING_CQE_F_32) != 0)
                {
                    extraCqeData = ExtraCqeData(cqeIdx + 1);
                    _ringHead++;
                }
                else if (_cqeLength == Native.CQE32_SIZE)
                {
                    extraCqeData = ExtraCqeData(cqeIdx + 1);
                }

                if ((flags & Native.IORING_CQE_F_SKIP) == 0)
                {
                    total++;
                    if (callback(res, flags, udata, extraCqeData))
                    {
                        realIo++;
                    }
                }

                if (_ringHead == tail)
                {
                    tail = ReadTail();
                }
            }

            return ((long)total << 32) | (uint)realIo;
        }
        finally
        {
            Thread.MemoryBarrier();
            Marshal.WriteInt32(_kHead, _ringHead);
        }
    }

    private UnmanagedMemoryStream ExtraCqeData(int cqeIdx)
    {
        if (_extraCqeData == null)
        {
            return null;
        }

        UnmanagedMemoryStream buffer = _extraCqeData[cqeIdx];
        buffer.Position = 0;
        return buffer;
    }

    public override string ToString()
    {
        if (_closed)
        {
            return "CompletionQueue [closed]";
        }

        var entries = new List<string>();
        int tail = ReadTail();
        int head = _ringHead;
        while (head != tail)
        {
            nint cqe = _completionQueueArray + CqeIdx(head++, _ringMask) * _cqeLength;
            long udata = Marshal.ReadInt64(cqe, CQE_USER_DATA_FIELD);
            int res = Marshal.ReadInt32(cqe, CQE_RES_FIELD);
            int flags = Marshal.ReadInt32(cqe, CQE_FLAGS_FIELD);
            if ((flags & Native.IORING_CQE_F_32) != 0)
            {
                head++;
            }

            entries.Add(FormattableString.Invariant($"(res={res}, , flags={flags}, , udata={udata}, )"));
        }

        return "CompletionQueue [" + string.Join(", ", entries) + "]";
    }

    private static int CqeIdx(int ringHead, int ringMask)
    {
        return ringHead & ringMask;
    }
}
