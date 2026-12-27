/*
 * Copyright 2011 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Sctp.Nio;

internal static class LinuxSctp
{
    private const int AF_INET = 2;
    private const int SOCK_STREAM = 1;
    private const int SOCK_CLOEXEC = 0x80000;
    private const int IPPROTO_SCTP = 132;
    private const int SCTP_INITMSG = 2;
    private const int SCTP_NODELAY = 3;
    private const int SCTP_EVENTS = 11;
    private const int SCTP_STATUS = 14;
    private const int SCTP_GET_LOCAL_ADDRS = 109;
    private const int SCTP_SNDRCV = 1;
    private const int SCTP_UNORDERED = 1;
    private const int MSG_EOR = 0x80;
    private const int MSG_NOSIGNAL = 0x4000;
    private const int EINTR = 4;
    private const int EAGAIN = 11;

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static extern int OpenSocket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static extern nint SendMessage(SafeSocketHandle socket, ref UnixDomainSocket.LinuxMessage message, int flags);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static extern nint ReceiveMessage(SafeSocketHandle socket, ref UnixDomainSocket.LinuxMessage message, int flags);

    internal static Socket Open()
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The native SCTP socket provider requires Linux.");
        }

        // The CLR protocol mapping rejects IPPROTO_SCTP. Adopt the kernel socket for NIO.
        int fd = OpenSocket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, IPPROTO_SCTP);
        if (fd < 0)
        {
            throw new SocketException(Marshal.GetLastPInvokeError());
        }

        var handle = new SafeSocketHandle(fd, true);
        try
        {
            return new Socket(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static bool IsSctpNoDelay(Socket socket)
    {
        return LinuxSocketOptions.GetFlag(socket, IPPROTO_SCTP, SCTP_NODELAY);
    }

    internal static void SetSctpNoDelay(Socket socket, bool enabled)
    {
        LinuxSocketOptions.SetFlag(socket, IPPROTO_SCTP, SCTP_NODELAY, enabled);
    }

    internal static void EnableDataIo(Socket socket)
    {
        socket.SetRawSocketOption(IPPROTO_SCTP, SCTP_EVENTS, new byte[] { 1 });
    }

    internal static InitMaxStreams GetInitMaxStreams(Socket socket)
    {
        Span<byte> init = stackalloc byte[8];
        if (socket.GetRawSocketOption(IPPROTO_SCTP, SCTP_INITMSG, init) != init.Length)
        {
            throw new IOException("Incomplete SCTP_INITMSG.");
        }

        return new InitMaxStreams(BitConverter.ToUInt16(init[2..]), BitConverter.ToUInt16(init));
    }

    internal static void SetInitMaxStreams(Socket socket, InitMaxStreams streams)
    {
        Span<byte> init = stackalloc byte[8];
        init.Clear();
        BitConverter.TryWriteBytes(init, streams.MaxOutStreams);
        BitConverter.TryWriteBytes(init[2..], streams.MaxInStreams);
        socket.SetRawSocketOption(IPPROTO_SCTP, SCTP_INITMSG, init);
    }

    internal static IPEndPoint LocalAddress(Socket socket)
    {
        if (!socket.IsBound)
        {
            return null;
        }

        // A wildcard SCTP bind expands to the association's concrete local addresses.
        Span<byte> addresses = stackalloc byte[1024];
        addresses[..8].Clear();
        int length = socket.GetRawSocketOption(IPPROTO_SCTP, SCTP_GET_LOCAL_ADDRS, addresses);
        if (length < 16 || BitConverter.ToUInt32(addresses[4..]) == 0)
        {
            return null;
        }

        var first = new SocketAddress(AddressFamily.InterNetwork, 16);
        addresses.Slice(8, first.Size).CopyTo(first.Buffer.Span);
        return (IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(first);
    }

    internal static Association Association(Socket socket)
    {
        // Linux sctp_status starts with the association id, state, window and four 16-bit counters.
        Span<byte> status = stackalloc byte[256];
        status.Clear();
        int length = socket.GetRawSocketOption(IPPROTO_SCTP, SCTP_STATUS, status);
        if (length < 20)
        {
            throw new IOException("Incomplete SCTP_STATUS.");
        }

        return new Association(BitConverter.ToInt32(status), BitConverter.ToUInt16(status[16..]),
                BitConverter.ToUInt16(status[18..]));
    }

    private sealed record MessageInfo(int Stream, int Protocol, bool Unordered, bool Complete) : IMessageInfo
    {
        public int StreamNumber()
        {
            return Stream;
        }

        public int PayloadProtocolID()
        {
            return Protocol;
        }

        public bool IsUnordered()
        {
            return Unordered;
        }

        public bool IsComplete()
        {
            return Complete;
        }
    }

    internal static int Receive(Socket socket, ByteBuf buffer, out IMessageInfo info)
    {
        return Transfer(socket, buffer, null, out info);
    }

    internal static int Send(Socket socket, SctpMessage packet)
    {
        return Transfer(socket, packet.Content(), packet, out _);
    }

    private static int Transfer(Socket socket, ByteBuf buffer, SctpMessage packet, out IMessageInfo info)
    {
        info = null;
        bool send = packet != null;
        int length = send ? buffer.ReadableBytes() : buffer.WritableBytes();
        byte[] bytes = new byte[length];
        int header = IntPtr.Size + 8;
        // A single cmsghdr followed by Linux sctp_sndrcvinfo.
        byte[] control = new byte[header + 32];
        if (send)
        {
            buffer.GetBytes(buffer.ReaderIndex(), bytes);
            nuint size = (nuint)control.Length;
            MemoryMarshal.Write(control, in size);
            BitConverter.TryWriteBytes(control.AsSpan(IntPtr.Size), IPPROTO_SCTP);
            BitConverter.TryWriteBytes(control.AsSpan(IntPtr.Size + 4), SCTP_SNDRCV);
            BitConverter.TryWriteBytes(control.AsSpan(header), checked((ushort)packet.StreamIdentifier()));
            BitConverter.TryWriteBytes(control.AsSpan(header + 4), (ushort)(packet.IsUnordered() ? SCTP_UNORDERED : 0));
            BinaryPrimitives.WriteInt32BigEndian(control.AsSpan(header + 8), packet.ProtocolIdentifier());
        }

        GCHandle dataPin = default;
        GCHandle controlPin = default;
        GCHandle iovPin = default;
        try
        {
            dataPin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            controlPin = GCHandle.Alloc(control, GCHandleType.Pinned);
            iovPin = GCHandle.Alloc(new nint[] { dataPin.AddrOfPinnedObject(), length }, GCHandleType.Pinned);
            var message = new UnixDomainSocket.LinuxMessage
            {
                Iov = iovPin.AddrOfPinnedObject(),
                IovLength = 1,
                Control = controlPin.AddrOfPinnedObject(),
                ControlLength = (nuint)control.Length
            };

            int result;
            while (true)
            {
                result = (int)(send ? SendMessage(socket.SafeHandle, ref message, MSG_NOSIGNAL) :
                        ReceiveMessage(socket.SafeHandle, ref message, 0));
                if (result >= 0)
                {
                    break;
                }

                int error = Marshal.GetLastPInvokeError();
                if (error == EAGAIN)
                {
                    return 0;
                }

                if (error != EINTR)
                {
                    throw new SocketException(error);
                }
            }

            if (send)
            {
                return result;
            }

            if (result == 0)
            {
                return -1;
            }

            if (message.ControlLength < (nuint)control.Length ||
                BitConverter.ToInt32(control, IntPtr.Size) != IPPROTO_SCTP ||
                BitConverter.ToInt32(control, IntPtr.Size + 4) != SCTP_SNDRCV)
            {
                throw new IOException("Missing SCTP_SNDRCV metadata.");
            }

            info = new MessageInfo(BitConverter.ToUInt16(control, header),
                    BinaryPrimitives.ReadInt32BigEndian(control.AsSpan(header + 8)),
                    (BitConverter.ToUInt16(control, header + 4) & SCTP_UNORDERED) != 0, (message.Flags & MSG_EOR) != 0);
            buffer.WriteBytes(bytes.AsSpan(0, result));
            return result;
        }
        finally
        {
            if (iovPin.IsAllocated)
            {
                iovPin.Free();
            }

            if (controlPin.IsAllocated)
            {
                controlPin.Free();
            }

            if (dataPin.IsAllocated)
            {
                dataPin.Free();
            }
        }
    }
}
