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

using System;
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class ZeroCopyBatch : ChannelOutboundBuffer.IMessageProcessor
{
    private static readonly int MERGED_MAX_SIZE = Math.Clamp(
            SystemPropertyUtil.GetInt("io.netty.iouring.zeroCopyMergedMaxSize", 64 * 1024), 1, 4 * 1024 * 1024);

    private readonly List<ByteBuf> _buffers = new();
    private bool _retained;
    private IovArray _iov;
    private MsgHdrMemoryArray _headers;
    private ByteBuf _merged;
    private int _runStart;
    private int _threshold;
    private long _smallBytes;
    private bool _hasLarge;
    private bool _scanning;

    internal ChannelOutboundBuffer.IMessageProcessor Scan(int threshold, IovArray iov)
    {
        _threshold = threshold;
        _iov = iov;
        _smallBytes = 0;
        _hasLarge = false;
        _scanning = true;
        return this;
    }

    internal bool ScannedLarge()
    {
        bool large = _hasLarge;
        _hasLarge = false;
        _scanning = false;
        return large;
    }

    internal void Collect(ChannelOutboundBuffer outbound, IovArray iov, int offset)
    {
        iov.Truncate(offset);
        outbound.ForEachFlushedMessage(this);
        AddMergedSmallBuffers();
    }

    internal long WriteMsgHdr(IovArray iov, int offset)
    {
        _headers = new MsgHdrMemoryArray(1);
        MsgHdrMemory header = _headers.NextHdr();
        header.Set(iov.MemoryAddress(offset), iov.Count() - offset);
        return header.Address();
    }

    internal bool AllocateMerged(IByteBufAllocator allocator)
    {
        if (_smallBytes != 0)
        {
            int capacity = (int)Math.Min(_smallBytes, MERGED_MAX_SIZE);
            try
            {
                _merged = allocator.DirectBuffer(capacity, capacity);
                _runStart = 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        return true;
    }

    public bool ProcessMessage(object msg)
    {
        if (_scanning)
        {
            int count = _iov.Count();
            bool added = _iov.ProcessMessage(msg);
            for (int i = count; i < _iov.Count(); i++)
            {
                long length = _iov.Length(i);
                if (length < _threshold)
                {
                    _smallBytes += length;
                }
                else if (_smallBytes <= MERGED_MAX_SIZE)
                {
                    _hasLarge = true;
                }
            }

            return added;
        }

        if (msg is not ByteBuf buffer)
        {
            return false;
        }

        foreach (var memory in buffer.ReadableSequence)
        {
            int length = memory.Length;
            if (length == 0)
            {
                continue;
            }

            if (length < _threshold)
            {
                if (_merged == null)
                {
                    return false;
                }

                int copied = Math.Min(length, _merged.WritableBytes());
                _merged.WriteBytes(memory.Span[..copied]);
                if (copied < length)
                {
                    return false;
                }

                continue;
            }

            if (!AddMergedSmallBuffers())
            {
                return false;
            }

            int count = _iov.Count();
            bool added = _iov.Add(memory);
            // Consecutive entries for the same ByteBuf share one reference count.
            if (_iov.Count() != count && (_buffers.Count == 0 || !ReferenceEquals(_buffers[^1], buffer)))
            {
                _buffers.Add(buffer);
            }

            if (!added)
            {
                return false;
            }
        }

        return true;
    }

    private bool AddMergedSmallBuffers()
    {
        if (_merged == null || _merged.WriterIndex() == _runStart)
        {
            return true;
        }

        if (!_iov.Add(_merged.ReadableMemory.Slice(_runStart, _merged.WriterIndex() - _runStart)))
        {
            return false;
        }

        _runStart = _merged.WriterIndex();
        return true;
    }

    internal void FreeDescriptors()
    {
        _headers?.Release();
        _headers = null;
    }

    internal void Retain()
    {
        if (!_retained)
        {
            foreach (ByteBuf buffer in _buffers)
            {
                buffer.Retain();
            }

            _retained = true;
        }
    }

    internal void TransferTo(PendingZeroCopyWrites.PendingWrite write)
    {
        foreach (ByteBuf buffer in _buffers)
        {
            // Shutdown may already have retained the buffer before the primary completion.
            write.Add(_retained ? buffer : buffer.Retain());
        }

        if (_merged != null)
        {
            write.Add(_merged);
            _merged = null;
        }

        _buffers.Clear();
        _retained = false;
        _iov = null;
    }

    internal void Release()
    {
        FreeDescriptors();
        _merged?.Release();
        _merged = null;
        if (_retained)
        {
            foreach (ByteBuf buffer in _buffers)
            {
                buffer.Release();
            }

            _retained = false;
        }

        _buffers.Clear();
        _iov = null;
    }
}
