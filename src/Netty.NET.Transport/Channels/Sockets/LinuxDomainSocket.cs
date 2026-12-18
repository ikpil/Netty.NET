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

internal static class LinuxDomainSocket
{
    private const int ScmRights = 1;
    private const int MsgCtrunc = 8;
    private const int MsgNoSignal = 0x4000;
    private const int MsgCmsgCloexec = 0x40000000;
    private const int Eintr = 4;
    private const int Eagain = 11;
    private const int FSetfl = 4;
    private const int ONonblock = 0x800;

    // Linux msghdr uses size_t for both iovlen and controllen.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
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
    private static extern nint SendMessage(SafeSocketHandle socket, ref Message message, int flags);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static extern nint ReceiveMessage(SafeSocketHandle socket, ref Message message, int flags);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int FileControl(SafeFileHandle descriptor, int command, int flags);

    private static readonly int HeaderSize = IntPtr.Size + 2 * sizeof(int);
    private static readonly int ControlSize = HeaderSize + IntPtr.Size;

    // A single pinned buffer holds the iovec, CMSG_SPACE(sizeof(int)) and one zero byte.
    private static Message PrepareMessage(IntPtr buffer)
    {
        IntPtr control = buffer + 2 * IntPtr.Size;
        Marshal.WriteIntPtr(buffer, control + ControlSize);
        Marshal.WriteIntPtr(buffer, IntPtr.Size, 1);
        return new Message
        {
            Iov = buffer,
            IovLength = 1,
            Control = control,
            ControlLength = (nuint)ControlSize
        };
    }

    internal static bool SendFd(SafeSocketHandle socket, SafeHandle descriptor)
    {
        bool acquired = false;
        var buffer = GCHandle.Alloc(new byte[2 * IntPtr.Size + ControlSize + 1], GCHandleType.Pinned);

        try
        {
            descriptor.DangerousAddRef(ref acquired);
            Message message = PrepareMessage(buffer.AddrOfPinnedObject());
            Marshal.WriteIntPtr(message.Control, HeaderSize + sizeof(int));
            Marshal.WriteInt32(message.Control, IntPtr.Size, LinuxSocketOptions.SolSocket);
            Marshal.WriteInt32(message.Control, IntPtr.Size + sizeof(int), ScmRights);
            Marshal.WriteInt32(message.Control, HeaderSize, descriptor.DangerousGetHandle().ToInt32());

            while (SendMessage(socket, ref message, MsgNoSignal) < 0)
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

    internal static int RecvFd(SafeSocketHandle socket, out SafeFileHandle descriptor)
    {
        descriptor = null;
        var buffer = GCHandle.Alloc(new byte[2 * IntPtr.Size + ControlSize + 1], GCHandleType.Pinned);

        try
        {
            for (;;)
            {
                Message message = PrepareMessage(buffer.AddrOfPinnedObject());
                nint received = ReceiveMessage(socket, ref message, MsgCmsgCloexec);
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
                    Marshal.ReadInt32(message.Control, IntPtr.Size) != LinuxSocketOptions.SolSocket ||
                    Marshal.ReadInt32(message.Control, IntPtr.Size + sizeof(int)) != ScmRights)
                {
                    if (truncated)
                    {
                        throw new IOException("Truncated ancillary data.");
                    }

                    continue;
                }

                long length = Marshal.ReadIntPtr(message.Control).ToInt64();
                if (length > (long)message.ControlLength || length > ControlSize)
                {
                    throw new IOException("Invalid ancillary data length.");
                }

                int count = CmsgHdr.NumFds(length, HeaderSize + sizeof(int), sizeof(int));
                if (truncated || count != 1)
                {
                    int toClose = CmsgHdr.NumFdsToClose(count, truncated);
                    for (int i = 0; i < toClose; i++)
                    {
                        new SafeFileHandle(Marshal.ReadInt32(message.Control, HeaderSize + i * sizeof(int)), true).Dispose();
                    }

                    throw new IOException("Expected exactly one file descriptor.");
                }

                int fd = Marshal.ReadInt32(message.Control, HeaderSize);
                var handle = new SafeFileHandle(fd, true);
                if (FileControl(handle, FSetfl, ONonblock) < 0)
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
