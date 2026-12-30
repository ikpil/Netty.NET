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
using System.Runtime.InteropServices;
using Netty.NET.Buffer;
using Netty.NET.Common;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IovArray : ChannelOutboundBuffer.IMessageProcessor
{
    internal const int IOV_MAX = 1024;
    internal static readonly int IOV_SIZE = 2 * IntPtr.Size;
    private readonly nint _address;
    private readonly int _capacity;
    private readonly NativeMemoryOwner _owner;
    private int _maxCount = IOV_MAX;
    private long _maxBytes = nint.MaxValue;
    private long _size;
    private int _count;

    internal IovArray(int capacity) : this(NativeMemoryAllocator.Shared.Allocate(checked(capacity * IOV_SIZE), clear: true))
    {
    }

    private IovArray(NativeMemoryOwner owner) : this(owner.Memory)
    {
        _owner = owner;
    }

    internal IovArray(Memory<byte> memory)
    {
        if (!BufferMemoryLease.TryGetAddress(memory, out _address))
        {
            throw new ArgumentException("iovec storage requires stable direct memory.", nameof(memory));
        }

        _capacity = Math.Min(IOV_MAX, memory.Length / IOV_SIZE);
    }

    internal void MaxCount(int maxCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        _maxCount = Math.Min(IOV_MAX, maxCount);
    }

    internal void MaxBytes(long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxBytes = Math.Min(nint.MaxValue, maxBytes);
    }

    internal void Release()
    {
        _owner?.Dispose();
    }

    public bool ProcessMessage(object msg)
    {
        return msg is ByteBuf buf && Add(buf, buf.ReaderIndex(), buf.ReadableBytes());
    }

    internal int Count()
    {
        return _count;
    }

    internal long Length(int index)
    {
        return Marshal.ReadIntPtr(MemoryAddress(index), IntPtr.Size);
    }

    internal nint MemoryAddress(int offset)
    {
        return _address + offset * IOV_SIZE;
    }

    internal void Truncate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _count);
        while (_count > count)
        {
            _size -= Marshal.ReadIntPtr(MemoryAddress(--_count), IntPtr.Size);
        }
    }

    internal bool Add(ByteBuf buffer, int index, int length)
    {
        foreach (var memory in buffer.AsReadOnlySequence(index, length))
        {
            if (!Add(memory))
            {
                return false;
            }
        }

        return true;
    }

    internal bool Add(ReadOnlyMemory<byte> memory)
    {
        // Allow the first entry to exceed the byte limit so the write can make progress.
        if (_count >= _capacity || _count >= _maxCount || (_count > 0 && _maxBytes - memory.Length < _size))
        {
            return false;
        }

        if (memory.IsEmpty)
        {
            return true;
        }

        if (!BufferMemoryLease.TryGetAddress(memory, out nint address))
        {
            throw new InvalidOperationException("io_uring requires stable direct memory.");
        }

        _size += memory.Length;
        nint entry = MemoryAddress(_count++);
        Marshal.WriteIntPtr(entry, address);
        Marshal.WriteIntPtr(entry, IntPtr.Size, memory.Length);
        return true;
    }
}
