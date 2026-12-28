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
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Netty.NET.Transport.Channels.Uring;

internal static class SockaddrIn
{
    private const int PORT_OFFSET = 2;
    private const int SIN_ADDR = 4;
    private const int SIN6_ADDR = 8;
    private const int SIN6_SCOPE_ID = 24;
    private static readonly byte[] IPV4_MAPPED_IPV6_PREFIX = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff];

    internal static int Set(bool ipv6, Span<byte> memory, IPEndPoint address)
    {
        return ipv6 ? SetIPv6(memory, address.Address, address.Port) : SetIPv4(memory, address.Address, address.Port);
    }

    internal static int SetIPv4(Span<byte> memory, IPAddress address, int port)
    {
        memory[..Native.SIZEOF_SOCKADDR_IN].Clear();
        MemoryMarshal.Write(memory, Native.AF_INET);
        BinaryPrimitives.WriteUInt16BigEndian(memory[PORT_OFFSET..], (ushort)port);
        address.MapToIPv4().TryWriteBytes(memory.Slice(SIN_ADDR, 4), out _);
        return Native.SIZEOF_SOCKADDR_IN;
    }

    internal static int SetIPv6(Span<byte> memory, IPAddress address, int port)
    {
        memory[..Native.SIZEOF_SOCKADDR_IN6].Clear();
        MemoryMarshal.Write(memory, Native.AF_INET6);
        BinaryPrimitives.WriteUInt16BigEndian(memory[PORT_OFFSET..], (ushort)port);
        Span<byte> bytes = memory[SIN6_ADDR..SIN6_SCOPE_ID];
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            IPV4_MAPPED_IPV6_PREFIX.CopyTo(bytes);
            address.TryWriteBytes(bytes[IPV4_MAPPED_IPV6_PREFIX.Length..], out _);
        }
        else
        {
            address.TryWriteBytes(bytes, out _);
            MemoryMarshal.Write(memory[SIN6_SCOPE_ID..], (uint)address.ScopeId);
        }

        return Native.SIZEOF_SOCKADDR_IN6;
    }

    internal static int SetUds(Span<byte> memory, UnixDomainSocketEndPoint address)
    {
        // ToString replaces the leading NUL of an abstract address with '@'.
        SocketAddress serialized = address.Serialize();
        ReadOnlySpan<byte> path = serialized.Buffer.Span[Native.SOCKADDR_UN_OFFSETOF_SUN_PATH..serialized.Size];
        if (!path.IsEmpty && path[0] != 0 && path[^1] == 0)
        {
            path = path[..^1];
        }

        return SetUds(memory, path);
    }

    internal static int SetUds(Span<byte> memory, string path)
    {
        return SetUds(memory, Encoding.UTF8.GetBytes(path));
    }

    private static int SetUds(Span<byte> memory, ReadOnlySpan<byte> path)
    {
        bool isAbstract = !path.IsEmpty && path[0] == 0;
        int requiredLength = isAbstract ? path.Length : path.Length + 1;
        if (requiredLength > Native.MAX_SUN_PATH_LEN)
        {
            throw new ArgumentException("path too long: " + Encoding.UTF8.GetString(path), nameof(path));
        }

        MemoryMarshal.Write(memory[Native.SOCKADDR_UN_OFFSETOF_SUN_FAMILY..], Native.AF_UNIX);
        Span<byte> sunPath = memory.Slice(Native.SOCKADDR_UN_OFFSETOF_SUN_PATH, requiredLength);
        path.CopyTo(sunPath);
        if (!isAbstract)
        {
            sunPath[path.Length] = 0;
        }

        return Native.SOCKADDR_UN_OFFSETOF_SUN_PATH + requiredLength;
    }

    internal static IPEndPoint GetIPv4(ReadOnlySpan<byte> memory)
    {
        int port = BinaryPrimitives.ReadUInt16BigEndian(memory[PORT_OFFSET..]);
        return new IPEndPoint(new IPAddress(memory.Slice(SIN_ADDR, 4)), port);
    }

    internal static IPEndPoint GetIPv6(ReadOnlySpan<byte> memory)
    {
        int port = BinaryPrimitives.ReadUInt16BigEndian(memory[PORT_OFFSET..]);
        ReadOnlySpan<byte> bytes = memory[SIN6_ADDR..SIN6_SCOPE_ID];
        if (bytes.StartsWith(IPV4_MAPPED_IPV6_PREFIX))
        {
            return new IPEndPoint(new IPAddress(bytes[IPV4_MAPPED_IPV6_PREFIX.Length..]), port);
        }

        uint scopeId = MemoryMarshal.Read<uint>(memory[SIN6_SCOPE_ID..]);
        return new IPEndPoint(new IPAddress(bytes, scopeId), port);
    }
}
