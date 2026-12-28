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
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Netty.NET.Transport.Channels.Sockets;

internal static class UnixDomainSocket
{
    private const int ScmRights = 1;
    internal static bool SupportsFileDescriptors => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private const int Eintr = 4;
    private const int FSetfd = 2;
    private const int FSetfl = 4;
    private const int FdCloexec = 1;
    private const int MsgCmsgCloexec = 0x40000000;
    private static readonly int SolSocket = OperatingSystem.IsMacOS() ? UnixSocketOptions.BsdSolSocket : LinuxSocketOptions.SolSocket;
    private static readonly int MsgCtrunc = OperatingSystem.IsMacOS() ? 0x20 : 8;
    private static readonly int MsgNoSignal = OperatingSystem.IsMacOS() ? 0x80000 : 0x4000;
    private static readonly int Eagain = OperatingSystem.IsMacOS() ? 35 : 11;
    private static readonly int ONonblock = OperatingSystem.IsMacOS() ? 4 : 0x800;

    // Linux msghdr uses size_t for both iovlen and controllen.
    [StructLayout(LayoutKind.Sequential)]
    internal struct LinuxMessage
    {
        public IntPtr Name;
        public uint NameLength;
        public IntPtr Iov;
        public nuint IovLength;
        public IntPtr Control;
        public nuint ControlLength;
        public int Flags;
    }

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static extern nint SendMessage(SafeSocketHandle socket, ref LinuxMessage message, int flags);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static extern nint ReceiveMessage(SafeSocketHandle socket, ref LinuxMessage message, int flags);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int FileControl(SafeFileHandle descriptor, int command, int flags);

    // Darwin uses int and socklen_t for the two lengths, even on 64-bit systems.
    [StructLayout(LayoutKind.Sequential)]
    private struct DarwinMessage
    {
        public IntPtr Name;
        public uint NameLength;
        public IntPtr Iov;
        public int IovLength;
        public IntPtr Control;
        public uint ControlLength;
        public int Flags;
    }

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static extern nint SendMessage(SafeSocketHandle socket, ref DarwinMessage message, int flags);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static extern nint ReceiveMessage(SafeSocketHandle socket, ref DarwinMessage message, int flags);

    // Apple ARM64 passes the variadic argument to fcntl on the stack after the eight register slots.
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int FileControlArm64(SafeFileHandle descriptor, int command,
        nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, int flags);

    private static int SetFlags(SafeFileHandle descriptor, int command, int flags)
    {
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return FileControlArm64(descriptor, command, 0, 0, 0, 0, 0, 0, flags);
        }

        return FileControl(descriptor, command, flags);
    }

    // Darwin aligns cmsghdr and its payload to four bytes. Linux uses sizeof(size_t).
    private static readonly int LengthSize = OperatingSystem.IsMacOS() ? sizeof(int) : IntPtr.Size;
    private static readonly int HeaderSize = LengthSize + 2 * sizeof(int);
    private static readonly int ControlSize = HeaderSize + LengthSize;

    // A single pinned buffer holds the iovec, CMSG_SPACE(sizeof(int)) and one zero byte.
    private static LinuxMessage PrepareMessage(IntPtr buffer)
    {
        IntPtr control = buffer + 2 * IntPtr.Size;
        Marshal.WriteIntPtr(buffer, control + ControlSize);
        Marshal.WriteIntPtr(buffer, IntPtr.Size, 1);
        return new LinuxMessage
        {
            Iov = buffer,
            IovLength = 1,
            Control = control,
            ControlLength = (nuint)ControlSize
        };
    }

    private static nint TransferMessage(SafeSocketHandle socket, ref LinuxMessage message, bool send)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return send ? SendMessage(socket, ref message, MsgNoSignal) :
                ReceiveMessage(socket, ref message, MsgCmsgCloexec);
        }

        var native = new DarwinMessage
        {
            Iov = message.Iov,
            IovLength = 1,
            Control = message.Control,
            ControlLength = (uint)ControlSize
        };

        if (send)
        {
            return SendMessage(socket, ref native, MsgNoSignal);
        }

        nint received = ReceiveMessage(socket, ref native, 0);
        message.ControlLength = native.ControlLength;
        message.Flags = native.Flags;
        return received;
    }

    internal static bool SendFd(SafeSocketHandle socket, SafeHandle descriptor)
    {
        bool acquired = false;
        var buffer = GCHandle.Alloc(new byte[2 * IntPtr.Size + ControlSize + 1], GCHandleType.Pinned);

        try
        {
            descriptor.DangerousAddRef(ref acquired);
            LinuxMessage message = PrepareMessage(buffer.AddrOfPinnedObject());
            if (LengthSize == sizeof(int))
            {
                Marshal.WriteInt32(message.Control, HeaderSize + sizeof(int));
            }
            else
            {
                Marshal.WriteIntPtr(message.Control, HeaderSize + sizeof(int));
            }

            Marshal.WriteInt32(message.Control, LengthSize, SolSocket);
            Marshal.WriteInt32(message.Control, LengthSize + sizeof(int), ScmRights);
            Marshal.WriteInt32(message.Control, HeaderSize, descriptor.DangerousGetHandle().ToInt32());

            while (TransferMessage(socket, ref message, true) < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == Eagain)
                {
                    return false;
                }

                if (error != Eintr)
                {
                    throw new IOException("sendmsg failed", new Win32Exception(error));
                }
            }

            return true;
        }
        finally
        {
            if (acquired)
            {
                descriptor.DangerousRelease();
            }

            buffer.Free();
        }
    }

    internal static SafeFileHandle ReadScmRights(nint control, nuint controlLength, bool truncated)
    {
        long length = LengthSize == sizeof(int) ? Marshal.ReadInt32(control) :
            Marshal.ReadIntPtr(control).ToInt64();
        if (length > (long)controlLength || length > ControlSize)
        {
            throw new IOException("Invalid ancillary data length.");
        }

        int count = CmsgHdr.NumFds(length, HeaderSize + sizeof(int), sizeof(int));
        if (truncated || count != 1)
        {
            int toClose = CmsgHdr.NumFdsToClose(count, truncated);
            for (int i = 0; i < toClose; i++)
            {
                new SafeFileHandle(Marshal.ReadInt32(control, HeaderSize + i * sizeof(int)), true).Dispose();
            }

            throw new IOException("Expected exactly one file descriptor.");
        }

        int fd = Marshal.ReadInt32(control, HeaderSize);
        return new SafeFileHandle(fd, true);
    }

    internal static int RecvFd(SafeSocketHandle socket, out SafeFileHandle descriptor)
    {
        descriptor = null;
        var buffer = GCHandle.Alloc(new byte[2 * IntPtr.Size + ControlSize + 1], GCHandleType.Pinned);

        try
        {
            for (;;)
            {
                LinuxMessage message = PrepareMessage(buffer.AddrOfPinnedObject());
                nint received = TransferMessage(socket, ref message, false);
                if (received == 0)
                {
                    return -1;
                }

                if (received < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == Eintr)
                    {
                        continue;
                    }

                    if (error == Eagain)
                    {
                        return 0;
                    }

                    throw new IOException("recvmsg failed", new Win32Exception(error));
                }

                // Only one cmsghdr fits, but its alignment padding can hold a second descriptor.
                bool truncated = (message.Flags & MsgCtrunc) != 0;
                if (message.ControlLength < (nuint)HeaderSize ||
                    Marshal.ReadInt32(message.Control, LengthSize) != SolSocket ||
                    Marshal.ReadInt32(message.Control, LengthSize + sizeof(int)) != ScmRights)
                {
                    if (truncated)
                    {
                        throw new IOException("Truncated ancillary data.");
                    }

                    continue;
                }

                var handle = ReadScmRights(message.Control, message.ControlLength, truncated);
                int fd = handle.DangerousGetHandle().ToInt32();
                // Darwin has no MSG_CMSG_CLOEXEC.
                if ((OperatingSystem.IsMacOS() && SetFlags(handle, FSetfd, FdCloexec) < 0) ||
                    SetFlags(handle, FSetfl, ONonblock) < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    handle.Dispose();
                    throw new IOException("fcntl failed", new Win32Exception(error));
                }

                descriptor = handle;
                // Zero is a valid Unix descriptor, but the read loop reserves zero for EAGAIN.
                return Math.Max(1, fd);
            }
        }
        finally
        {
            buffer.Free();
        }
    }
}
