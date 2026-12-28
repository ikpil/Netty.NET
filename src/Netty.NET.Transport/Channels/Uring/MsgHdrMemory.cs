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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class MsgHdrMemory
{
    private static readonly int SIZEOF_MSGHDR = Marshal.SizeOf<UnixDomainSocket.LinuxMessage>();
    internal const int SIZEOF_SOCKADDR_STORAGE = 128;
    private static readonly int SIZEOF_IOVEC = 2 * IntPtr.Size;
    private static readonly int CMSG_DATA_OFFSET = IntPtr.Size + 2 * sizeof(int);
    private static readonly int CMSG_SPACE = CMSG_DATA_OFFSET + IntPtr.Size;
    private const int SCM_RIGHTS = 1;
    private const int MSG_CTRUNC = 8;
    private const int SOL_UDP = 17;
    private const int UDP_SEGMENT = 103;
    internal static readonly int MSG_HDR_SIZE = SIZEOF_MSGHDR + SIZEOF_SOCKADDR_STORAGE + SIZEOF_IOVEC + CMSG_SPACE;

    private readonly Memory<byte> _msgHdrMemory;
    private readonly Memory<byte> _socketAddrMemory;
    private readonly Memory<byte> _iovMemory;
    private readonly Memory<byte> _cmsgDataMemory;
    private readonly nint _msgHdrMemoryAddress;
    private readonly short _idx;

    internal MsgHdrMemory(short idx, Memory<byte> msgHdrMemoryArray)
    {
        _idx = idx;
        int offset = idx * MSG_HDR_SIZE;
        _msgHdrMemory = msgHdrMemoryArray.Slice(offset, SIZEOF_MSGHDR);
        offset += SIZEOF_MSGHDR;
        _socketAddrMemory = msgHdrMemoryArray.Slice(offset, SIZEOF_SOCKADDR_STORAGE);
        offset += SIZEOF_SOCKADDR_STORAGE;
        _iovMemory = msgHdrMemoryArray.Slice(offset, SIZEOF_IOVEC);
        offset += SIZEOF_IOVEC;
        _cmsgDataMemory = msgHdrMemoryArray.Slice(offset, CMSG_SPACE);

        if (!BufferMemoryLease.TryGetAddress(_msgHdrMemory, out _msgHdrMemoryAddress))
        {
            throw new NotSupportedException("Message headers require stable direct memory.");
        }
    }

    internal void Set(Socket socket, IPEndPoint address, nint bufferAddress, int length, short segmentSize)
    {
        int addressLength = SetSocketAddress(socket, address);
        Span<nint> iov = MemoryMarshal.Cast<byte, nint>(_iovMemory.Span);
        iov[0] = bufferAddress;
        iov[1] = length;
        SetMessage(addressLength, _msgHdrMemoryAddress + SIZEOF_MSGHDR + SIZEOF_SOCKADDR_STORAGE, 1, segmentSize);
    }

    internal void PrepRecvReadFd()
    {
        // A Unix stream requires one payload byte. Its unused address storage stays pinned with the header.
        Span<nint> iov = MemoryMarshal.Cast<byte, nint>(_iovMemory.Span);
        iov[0] = _msgHdrMemoryAddress + SIZEOF_MSGHDR;
        iov[1] = 1;
        _cmsgDataMemory.Span.Clear();
        ref var message = ref MemoryMarshal.AsRef<UnixDomainSocket.LinuxMessage>(_msgHdrMemory.Span);
        message = default;
        message.Iov = _msgHdrMemoryAddress + SIZEOF_MSGHDR + SIZEOF_SOCKADDR_STORAGE;
        message.IovLength = 1;
        message.Control = message.Iov + SIZEOF_IOVEC;
        message.ControlLength = (nuint)CMSG_SPACE;
    }

    internal void SetScmRightsFd(int fd)
    {
        PrepRecvReadFd();
        Span<byte> control = _cmsgDataMemory.Span;
        MemoryMarshal.Write(control, (nuint)(CMSG_DATA_OFFSET + sizeof(int)));
        MemoryMarshal.Write(control[IntPtr.Size..], LinuxSocketOptions.SolSocket);
        MemoryMarshal.Write(control[(IntPtr.Size + sizeof(int))..], SCM_RIGHTS);
        MemoryMarshal.Write(control[CMSG_DATA_OFFSET..], fd);
    }

    internal SafeFileHandle GetScmRightsFd()
    {
        ref var message = ref MemoryMarshal.AsRef<UnixDomainSocket.LinuxMessage>(_msgHdrMemory.Span);
        if (message.ControlLength < (nuint)CMSG_DATA_OFFSET)
        {
            throw new IOException("Received no ancillary data while expecting a SCM_RIGHTS file descriptor.");
        }

        ReadOnlySpan<byte> control = _cmsgDataMemory.Span;
        int level = MemoryMarshal.Read<int>(control[IntPtr.Size..]);
        int type = MemoryMarshal.Read<int>(control[(IntPtr.Size + sizeof(int))..]);
        if (level != LinuxSocketOptions.SolSocket || type != SCM_RIGHTS)
        {
            throw new IOException($"Received unexpected cmsg (level: {level}, type: {type})");
        }

        return UnixDomainSocket.ReadScmRights(message.Control, message.ControlLength, (message.Flags & MSG_CTRUNC) != 0);
    }

    internal bool HasPort()
    {
        return _socketAddrMemory.Span[2] != 0 || _socketAddrMemory.Span[3] != 0;
    }

    internal DatagramPacket Get(Socket socket, IPEndPoint local, ByteBuf buffer, int length)
    {
        IPEndPoint sender = socket.AddressFamily == AddressFamily.InterNetworkV6
                ? SockaddrIn.GetIPv6(_socketAddrMemory.Span)
                : SockaddrIn.GetIPv4(_socketAddrMemory.Span);
        nint start = MemoryMarshal.Read<nint>(_iovMemory.Span);
        int offset = checked((int)(start - IoUring.MemoryAddress(buffer)));
        return new DatagramPacket(buffer.RetainedSlice(offset, length), local, sender);
    }

    internal int IovLength()
    {
        return (int)MemoryMarshal.AsRef<UnixDomainSocket.LinuxMessage>(_msgHdrMemory.Span).IovLength;
    }

    internal void Set(nint iovArray, int length)
    {
        ref var message = ref MemoryMarshal.AsRef<UnixDomainSocket.LinuxMessage>(_msgHdrMemory.Span);
        message.NameLength = 0;
        message.Name = 0;
        message.Iov = iovArray;
        message.IovLength = (nuint)length;
        message.Control = 0;
        message.ControlLength = 0;
    }

    internal void SetWithIovArrayAddress(Socket socket, IPEndPoint address, nint iovArrayAddress,
        int iovArrayLength, short segmentSize)
    {
        int addressLength = SetSocketAddress(socket, address);
        SetMessage(addressLength, iovArrayAddress, iovArrayLength, segmentSize);
    }

    private int SetSocketAddress(Socket socket, IPEndPoint address)
    {
        return SetSocketAddress(socket, address, _socketAddrMemory.Span);
    }

    internal static int SetSocketAddress(Socket socket, IPEndPoint address, Span<byte> destination)
    {
        bool ipv6 = socket.AddressFamily == AddressFamily.InterNetworkV6;
        if (address == null)
        {
            destination.Clear();
            return SocketAddress.GetMaximumAddressSize(socket.AddressFamily);
        }

        return SockaddrIn.Set(ipv6, destination, address);
    }

    private void SetMessage(int addressLength, nint iovAddress, int iovLength, short segmentSize)
    {
        ref var message = ref MemoryMarshal.AsRef<UnixDomainSocket.LinuxMessage>(_msgHdrMemory.Span);
        message.NameLength = (uint)addressLength;
        message.Name = _msgHdrMemoryAddress + SIZEOF_MSGHDR;
        message.Iov = iovAddress;
        message.IovLength = (nuint)iovLength;

        if (segmentSize > 0)
        {
            Span<byte> control = _cmsgDataMemory.Span;
            nuint len = (nuint)(CMSG_DATA_OFFSET + sizeof(ushort));
            MemoryMarshal.Write(control, in len);
            BitConverter.TryWriteBytes(control[IntPtr.Size..], SOL_UDP);
            BitConverter.TryWriteBytes(control[(IntPtr.Size + sizeof(int))..], UDP_SEGMENT);
            BitConverter.TryWriteBytes(control[CMSG_DATA_OFFSET..], segmentSize);
            message.Control = _msgHdrMemoryAddress + MSG_HDR_SIZE - CMSG_SPACE;
            message.ControlLength = len;
        }
        else
        {
            message.Control = 0;
            message.ControlLength = 0;
        }
    }

    internal short Idx()
    {
        return _idx;
    }

    internal nint Address()
    {
        return _msgHdrMemoryAddress;
    }

    internal void Release()
    {
        // Array entries borrow all four slices. Only the array releases their shared storage.
    }
}
