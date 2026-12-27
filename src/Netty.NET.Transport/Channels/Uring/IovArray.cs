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

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IovArray
{
    internal const int IOV_MAX = 1024;
    internal static readonly int IOV_SIZE = 2 * IntPtr.Size;
    private readonly nint _address;
    private readonly int _capacity;
    private int _count;

    internal IovArray(Memory<byte> memory)
    {
        if (!BufferMemoryLease.TryGetAddress(memory, out _address))
        {
            throw new ArgumentException("iovec storage requires stable direct memory.", nameof(memory));
        }

        _capacity = Math.Min(IOV_MAX, memory.Length / IOV_SIZE);
    }

    internal int Count()
    {
        return _count;
    }

    internal nint MemoryAddress(int offset)
    {
        return _address + offset * IOV_SIZE;
    }

    internal void Truncate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _count);
        _count = count;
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
        if (_count == _capacity)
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

        nint entry = MemoryAddress(_count++);
        Marshal.WriteIntPtr(entry, address);
        Marshal.WriteIntPtr(entry, IntPtr.Size, memory.Length);
        return true;
    }
}
