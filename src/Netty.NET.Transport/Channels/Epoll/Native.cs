/*
 * Copyright 2013 The Netty Project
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
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Netty.NET.Transport.Channels.Epoll;

internal static class Native
{
    internal const int EPOLLIN = 1;
    private const int EPOLL_CTL_ADD = 1;
    private const int CLOEXEC = 0x80000;
    private const int NONBLOCK = 0x800;
    private const int CLOCK_MONOTONIC = 1;
    private const int EINTR = 4;
    private const int EAGAIN = 11;

    [DllImport("libc", EntryPoint = "epoll_create1", SetLastError = true)]
    private static extern int EpollCreate1(int flags);

    [DllImport("libc", EntryPoint = "epoll_create", SetLastError = true)]
    private static extern int EpollCreate(int size);

    [DllImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    private static extern int EventFd(uint initialValue, int flags);

    [DllImport("libc", EntryPoint = "timerfd_create", SetLastError = true)]
    private static extern int TimerFdCreate(int clock, int flags);

    [DllImport("libc", EntryPoint = "epoll_ctl", SetLastError = true)]
    private static extern int EpollCtl(SafeFileHandle epoll, int operation, SafeFileHandle fd, byte[] entry);

    [DllImport("libc", EntryPoint = "epoll_wait", SetLastError = true)]
    private static extern int EpollWait(SafeFileHandle epoll, [Out] byte[] events, int length, int timeout);

    [DllImport("libc", EntryPoint = "eventfd_write", SetLastError = true)]
    private static extern int EventFdWrite0(SafeFileHandle fd, ulong value);

    [DllImport("libc", EntryPoint = "eventfd_read", SetLastError = true)]
    private static extern int EventFdRead(SafeFileHandle fd, out ulong value);

    internal static SafeFileHandle NewEpollCreate()
    {
        try
        {
            return Descriptor(EpollCreate1(CLOEXEC), "epoll_create1");
        }
        catch (EntryPointNotFoundException)
        {
            // The size is ignored but must be positive.
            return Descriptor(EpollCreate(126), "epoll_create");
        }
    }

    internal static SafeFileHandle NewEventFd()
    {
        return Descriptor(EventFd(0, CLOEXEC | NONBLOCK), "eventfd");
    }

    internal static SafeFileHandle NewTimerFd()
    {
        return Descriptor(TimerFdCreate(CLOCK_MONOTONIC, CLOEXEC | NONBLOCK), "timerfd_create");
    }

    private static SafeFileHandle Descriptor(int fd, string operation)
    {
        if (fd < 0)
        {
            throw new IOException(operation + " failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return new SafeFileHandle(fd, true);
    }

    internal static void EpollCtlAdd(SafeFileHandle epoll, SafeFileHandle fd, int flags)
    {
        byte[] entry = EpollEventArray.CreateEvent(flags, fd.DangerousGetHandle().ToInt32());
        if (EpollCtl(epoll, EPOLL_CTL_ADD, fd, entry) < 0)
        {
            throw new IOException("epoll_ctl failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    internal static int EpollWait(SafeFileHandle epoll, EpollEventArray events, bool immediatePoll)
    {
        return EpollWait(epoll, events, immediatePoll ? 0 : -1);
    }

    internal static int EpollWait(SafeFileHandle epoll, EpollEventArray events, int timeoutMillis)
    {
        long deadline = timeoutMillis > 0 ? Environment.TickCount64 + timeoutMillis : 0;

        for (;;)
        {
            int ready = EpollWait(epoll, events.Memory, events.Length(), timeoutMillis);
            if (ready >= 0)
            {
                return ready;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error != EINTR)
            {
                throw new IOException("epoll_wait failed", new Win32Exception(error));
            }

            if (timeoutMillis > 0)
            {
                long now = Environment.TickCount64;
                if (now >= deadline)
                {
                    return 0;
                }

                timeoutMillis = (int)(deadline - now);
            }
        }
    }

    internal static void EventFdWrite(SafeFileHandle fd, ulong value)
    {
        while (EventFdWrite0(fd, value) < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != EAGAIN)
            {
                throw new IOException("eventfd_write failed", new Win32Exception(error));
            }

            // Drain the counter before retrying a write that would block.
            if (EventFdRead(fd, out _) < 0 && Marshal.GetLastPInvokeError() != EAGAIN)
            {
                throw new IOException("eventfd_read failed", new Win32Exception(Marshal.GetLastPInvokeError()));
            }
        }
    }
}
