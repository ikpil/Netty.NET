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
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringBufferRing
{
    private readonly SafeFileHandle _ringFd;
    private readonly nint _ioUringBufRing;
    private readonly short _entries;
    private readonly short _mask;
    private readonly short _bufferGroupId;
    private readonly ByteBuf[] _buffers;
    private readonly IIoUringBufferRingAllocator _allocator;
    private readonly bool _batchAllocation;
    private readonly IoUringBufferRingExhaustedEvent _exhaustedEvent;
    private readonly RingConsumer _ringConsumer;
    private readonly bool _incremental;
    private readonly int _batchSize;
    private bool _corrupted;
    private bool _closed;
    private int _usableBuffers;
    private int _allocatedBuffers;
    private bool _needExpand;
    private short _lastGeneratedBid;

    internal IoUringBufferRing(SafeFileHandle ringFd, nint ioUringBufRing, short entries, int batchSize,
        short bufferGroupId, bool incremental, IIoUringBufferRingAllocator allocator, bool batchAllocation)
    {
        Debug.Assert(entries % 2 == 0);
        Debug.Assert(batchSize % 2 == 0);
        _batchSize = batchSize;
        _ioUringBufRing = ioUringBufRing;
        _entries = entries;
        _mask = (short)(entries - 1);
        _bufferGroupId = bufferGroupId;
        _ringFd = ringFd;
        _buffers = new ByteBuf[entries];
        _incremental = incremental;
        _allocator = allocator;
        _batchAllocation = batchAllocation;
        _ringConsumer = new RingConsumer(this);
        _exhaustedEvent = new IoUringBufferRingExhaustedEvent(bufferGroupId);
    }

    internal bool IsUsable()
    {
        return !_closed && !_corrupted;
    }

    internal void Initialize()
    {
        Fill(0, _batchSize);
        _allocatedBuffers = _batchSize;
    }

    private sealed class RingConsumer(IoUringBufferRing ring)
    {
        private int _expectedBuffers;
        private short _num;
        private short _bid;
        private short _oldTail;

        internal short Fill(short startBid, int numBuffers)
        {
            _oldTail = Marshal.ReadInt16(ring._ioUringBufRing, Native.IO_URING_BUFFER_RING_TAIL);
            _num = 0;
            _bid = startBid;
            _expectedBuffers = numBuffers;

            try
            {
                if (ring._batchAllocation)
                {
                    ring._allocator.AllocateBatch(Accept, numBuffers);
                }
                else
                {
                    for (int i = 0; i < numBuffers; i++)
                    {
                        Add(_oldTail, _bid++, _num++, ring._allocator.Allocate());
                    }
                }
            }
            catch
            {
                ring._corrupted = true;
                ring.ReleaseBuffers();
                throw;
            }

            PublishTail((short)(_oldTail + _num));
            return (short)(_bid - 1);
        }

        internal void Fill(short bid)
        {
            short tail = Marshal.ReadInt16(ring._ioUringBufRing, Native.IO_URING_BUFFER_RING_TAIL);
            Add(tail, bid, 0, ring._allocator.Allocate());
            PublishTail((short)(tail + 1));
        }

        private void PublishTail(short tail)
        {
            // Publish the descriptors before the kernel observes the new tail.
            Thread.MemoryBarrier();
            Marshal.WriteInt16(ring._ioUringBufRing, Native.IO_URING_BUFFER_RING_TAIL, tail);
        }

        private void Accept(ByteBuf byteBuf)
        {
            if (!ring.IsUsable())
            {
                byteBuf.Release();
                throw new InvalidOperationException("Already closed");
            }

            if (_expectedBuffers == _num)
            {
                byteBuf.Release();
                throw new InvalidOperationException("Produced too many buffers");
            }

            Add(_oldTail, _bid++, _num++, byteBuf);
        }

        private void Add(int tail, short bid, int offset, ByteBuf byteBuf)
        {
            int ringIndex = (tail + offset) & ring._mask;
            Debug.Assert(ring._buffers[bid] == null);

            try
            {
                nint memoryAddress = IoUring.MemoryAddress(byteBuf) + byteBuf.WriterIndex();
                int writable = byteBuf.WritableBytes();
                nint position = ring._ioUringBufRing + Native.SIZEOF_IOURING_BUF * ringIndex;
                Marshal.WriteInt64(position, Native.IOURING_BUFFER_OFFSETOF_ADDR, memoryAddress);
                Marshal.WriteInt32(position, Native.IOURING_BUFFER_OFFSETOF_LEN, writable);
                Marshal.WriteInt16(position, Native.IOURING_BUFFER_OFFSETOF_BID, bid);
                ring._buffers[bid] = byteBuf;
            }
            catch
            {
                byteBuf.Release();
                throw;
            }
        }
    }

    internal bool Expand()
    {
        _needExpand = true;
        return _allocatedBuffers < _buffers.Length;
    }

    private void Fill(short startBid, int buffers)
    {
        if (!IsUsable())
        {
            return;
        }

        Debug.Assert(buffers % 2 == 0);
        _lastGeneratedBid = _ringConsumer.Fill(startBid, buffers);
        _usableBuffers += buffers;
    }

    private void Fill(short bid)
    {
        if (!IsUsable())
        {
            return;
        }

        _ringConsumer.Fill(bid);
        _usableBuffers++;
    }

    internal IoUringBufferRingExhaustedEvent GetExhaustedEvent()
    {
        return _exhaustedEvent;
    }

    internal int AttemptedBytesRead(short bid)
    {
        return _buffers[bid].WritableBytes();
    }

    private int CalculateNextBufferBatch()
    {
        return Math.Min(_batchSize, _entries - _allocatedBuffers);
    }

    internal ByteBuf UseBuffer(short bid, int read, bool more)
    {
        Debug.Assert(read > 0);
        ByteBuf byteBuf = _buffers[bid];
        _allocator.LastBytesRead(byteBuf.WritableBytes(), read);

        // A bundle total can span multiple entries. The caller walks the remainder with NextBid.
        int len = Math.Min(read, byteBuf.WritableBytes());
        ByteBuf buffer = byteBuf.RetainedSlice(byteBuf.WriterIndex(), len);
        byteBuf.WriterIndex(byteBuf.WriterIndex() + len);

        if (_incremental && more && byteBuf.IsWritable())
        {
            return buffer;
        }

        _buffers[bid] = null;
        byteBuf.Release();

        if (--_usableBuffers == 0)
        {
            int numBuffers = _allocatedBuffers;
            if (_needExpand)
            {
                _needExpand = false;
                numBuffers += CalculateNextBufferBatch();
            }

            Fill(0, numBuffers);
            _allocatedBuffers = numBuffers;
            Debug.Assert(_allocatedBuffers % 2 == 0);
        }
        else if (!_batchAllocation)
        {
            Fill(bid);

            // Grow only after posting the last generated id to preserve sequential bundle order.
            if (_needExpand && _lastGeneratedBid == bid)
            {
                _needExpand = false;
                int numBuffers = CalculateNextBufferBatch();
                Fill((short)(bid + 1), numBuffers);
                _allocatedBuffers += numBuffers;
                Debug.Assert(_allocatedBuffers % 2 == 0);
            }
        }

        return buffer;
    }

    internal int AllocatedBuffers()
    {
        return _allocatedBuffers;
    }

    // Capture the count before UseBuffer, which may grow the ring during a bundle.
    internal short NextBid(short bid, int allocatedBuffers)
    {
        return (short)((bid + 1) % allocatedBuffers);
    }

    internal short BufferGroupId()
    {
        return _bufferGroupId;
    }

    internal void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Native.IoUringUnRegisterBufRing(_ringFd, _ioUringBufRing, _entries, _bufferGroupId);
        ReleaseBuffers();
    }

    private void ReleaseBuffers()
    {
        for (int i = 0; i < _buffers.Length; i++)
        {
            _buffers[i]?.Release();
            _buffers[i] = null;
        }
    }
}
