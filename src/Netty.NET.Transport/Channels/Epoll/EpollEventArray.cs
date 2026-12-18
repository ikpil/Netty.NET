/*
 * Copyright 2015 The Netty Project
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

namespace Netty.NET.Transport.Channels.Epoll;

internal sealed class EpollEventArray
{
    // Linux packs epoll_event on x86-64. Other supported 64-bit ABIs align the data union to 8 bytes.
    private static readonly int DataOffset = RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 or Architecture.X86 => 4,
        Architecture.Arm or Architecture.Arm64 or Architecture.LoongArch64 or Architecture.S390x or Architecture.Ppc64le => 8,
        _ => throw new PlatformNotSupportedException("Unknown epoll_event layout.")
    };
    private static readonly int EventSize = DataOffset + sizeof(ulong);

    internal byte[] Memory { get; }

    internal EpollEventArray(int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        Memory = new byte[checked(length * EventSize)];
    }

    internal int Length()
    {
        return Memory.Length / EventSize;
    }

    internal int Fd(int index)
    {
        return BitConverter.ToInt32(Memory, checked(index * EventSize + DataOffset));
    }

    internal static byte[] CreateEvent(int flags, int fd)
    {
        byte[] entry = new byte[EventSize];
        BitConverter.TryWriteBytes(entry, flags);
        BitConverter.TryWriteBytes(entry.AsSpan(DataOffset), fd);
        return entry;
    }
}
