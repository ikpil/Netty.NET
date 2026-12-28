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
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal static class Native
{
    internal const int SIZEOF_SOCKADDR_IN = 16;
    internal const int SIZEOF_SOCKADDR_IN6 = 28;
    internal const int SOCKADDR_UN_OFFSETOF_SUN_FAMILY = 0;
    internal const int SOCKADDR_UN_OFFSETOF_SUN_PATH = 2;
    internal const int MAX_SUN_PATH_LEN = 108;
    internal const int SIZEOF_SOCKADDR_UN = SOCKADDR_UN_OFFSETOF_SUN_PATH + MAX_SUN_PATH_LEN;
    internal const ushort AF_UNIX = 1;
    internal const ushort AF_INET = 2;
    internal const ushort AF_INET6 = 10;

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int FileControl(SafeHandle descriptor, int command, int value);

    internal static SafeFileHandle DuplicateFd(SafeHandle descriptor)
    {
        const int F_DUPFD_CLOEXEC = 1030;
        int fd = FileControl(descriptor, F_DUPFD_CLOEXEC, 0);
        if (fd < 0)
        {
            throw new IOException("fcntl(F_DUPFD_CLOEXEC)", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return new SafeFileHandle(fd, true);
    }

    internal static int GetFd(DefaultFileRegion region)
    {
        return (int)region.FileChannel().SafeFileHandle.DangerousGetHandle();
    }

    private const int SYS_IO_URING_SETUP = 425;
    private const int SYS_IO_URING_ENTER = 426;
    private const int IORING_REGISTER_ENABLE_RINGS = 12;
    private const int IORING_REGISTER_RING_FDS = 20;
    private const int IORING_UNREGISTER_RING_FDS = 21;
    internal const uint IORING_SETUP_R_DISABLED = 1 << 6;
    internal const uint IORING_SETUP_SUBMIT_ALL = 1 << 7;
    internal const uint IORING_SETUP_CQE32 = 1 << 11;
    internal const uint IORING_SETUP_CQE_MIXED = 1 << 18;
    internal const uint IORING_FEAT_NODROP = 1 << 1;
    internal const uint IORING_FEAT_NO_IOWAIT = 1 << 17;
    internal const int IORING_SQ_CQ_OVERFLOW = 1 << 1;
    internal const int IORING_ENTER_GETEVENTS = 1;
    internal const int IORING_ENTER_REGISTERED_RING = 1 << 4;
    internal const int IORING_ENTER_NO_IOWAIT = 1 << 7;
    internal const int IORING_CQE_F_SKIP = 1 << 5;
    internal const int IORING_CQE_F_32 = 1 << 15;
    internal const int IORING_NOP_CQE32 = 1 << 5;
    internal const int CQE_SIZE = 16;
    internal const int CQE32_SIZE = 32;
    private const int SYS_IO_URING_REGISTER = 427;
    private const int IORING_REGISTER_PROBE = 8;
    private const int IORING_REGISTER_PBUF_RING = 22;
    private const int IORING_UNREGISTER_PBUF_RING = 23;
    internal const uint IORING_SETUP_CQSIZE = 1 << 3;
    internal const uint IORING_SETUP_NO_SQARRAY = 1 << 16;
    internal const uint IORING_SETUP_SINGLE_ISSUER = 1 << 12;
    internal const uint IORING_SETUP_DEFER_TASKRUN = 1 << 13;
    private const uint IORING_SETUP_CLAMP = 1 << 4;
    private const uint IORING_SETUP_TASKRUN_FLAG = 1 << 9;
    internal const int IORING_SQ_TASKRUN = 1 << 2;
    internal const int ERRNO_EBADF_NEGATIVE = -9;
    internal const int ERRNO_EAGAIN_NEGATIVE = -11;
    internal const int ERROR_EALREADY_NEGATIVE = -114;
    internal const int ERRNO_EINPROGRESS_NEGATIVE = -115;
    internal const int ERRNO_ECANCELED_NEGATIVE = -125;
    internal const int MAX_SKB_FRAGS = 17;
    internal const int MSG_FASTOPEN = 0x20000000;
    internal const int MSG_DONTWAIT = 0x40;
    internal const int POLLIN = 1;
    internal const int POLLOUT = 4;
    internal const int POLLRDHUP = 0x2000;
    internal const int IORING_POLL_ADD_MULTI = 1;
    internal const int IORING_CQE_F_SOCK_NONEMPTY = 1 << 2;
    internal const uint IORING_FEAT_RECVSEND_BUNDLE = 1 << 14;
    internal const short IORING_ACCEPT_DONTWAIT = 1 << 1;
    internal const short IORING_ACCEPT_POLL_FIRST = 1 << 2;
    internal const short IORING_ACCEPT_MULTISHOT = 1;
    internal const int ERRNO_NOBUFS_NEGATIVE = -105;
    internal const byte IOSQE_BUFFER_SELECT = 1 << 5;
    internal const int IORING_CQE_F_BUFFER = 1;
    internal const int IORING_CQE_F_BUF_MORE = 1 << 4;
    internal const int IORING_CQE_BUFFER_SHIFT = 16;
    internal const short IORING_RECVSEND_POLL_FIRST = 1;
    internal const short IORING_RECV_MULTISHOT = 1 << 1;
    internal const short IORING_RECVSEND_BUNDLE = 1 << 4;
    internal const int IORING_CQE_F_NOTIF = 1 << 3;
    internal const int IORING_CQE_F_MORE = 1 << 1;
    internal const byte IOSQE_IO_DRAIN = 1 << 1;
    internal const byte IOSQE_LINK = 1 << 2;
    internal const byte IOSQE_HARDLINK = 1 << 3;
    internal const byte IOSQE_CQE_SKIP_SUCCESS = 1 << 6;
    internal const int IOU_PBUF_RING_INC = 2;
    private const int IORING_REGISTER_IOWQ_MAX_WORKERS = 19;
    private const int IO_URING_OP_SUPPORTED = 1;
    private const uint IORING_FEAT_SINGLE_MMAP = 1;
    internal const uint IORING_FEAT_SUBMIT_STABLE = 1 << 2;
    private const int IORING_OFF_SQ_RING = 0;
    private const int IORING_OFF_CQ_RING = 0x8000000;
    private const int IORING_OFF_SQES = 0x10000000;
    private const int PROT_READ_WRITE = 3;
    private const int MAP_SHARED_POPULATE = 0x8001;
    private const int MAP_PRIVATE_ANONYMOUS = 0x22;
    internal const int SIZEOF_IOURING_BUF = 16;
    internal const int IOURING_BUFFER_OFFSETOF_ADDR = 0;
    internal const int IOURING_BUFFER_OFFSETOF_LEN = 8;
    internal const int IOURING_BUFFER_OFFSETOF_BID = 12;
    internal const int IO_URING_BUFFER_RING_TAIL = 14;

    internal const byte IORING_OP_NOP = 0;
    internal const byte IORING_OP_WRITEV = 2;
    internal const byte IORING_OP_POLL_ADD = 6;
    internal const byte IORING_OP_POLL_REMOVE = 7;
    internal const byte IORING_OP_SENDMSG = 9;
    internal const byte IORING_OP_RECVMSG = 10;
    internal const byte IORING_OP_TIMEOUT = 11;
    internal const byte IORING_OP_ACCEPT = 13;
    internal const byte IORING_OP_ASYNC_CANCEL = 14;
    internal const byte IORING_OP_CONNECT = 16;
    internal const byte IORING_OP_CLOSE = 19;
    internal const byte IORING_OP_READ = 22;
    internal const byte IORING_OP_WRITE = 23;
    internal const byte IORING_OP_SEND = 26;
    internal const byte IORING_OP_RECV = 27;
    internal const byte IORING_OP_SPLICE = 30;
    internal const byte IORING_OP_SHUTDOWN = 34;
    internal const byte IORING_OP_SOCKET = 45;
    internal const byte IORING_OP_SEND_ZC = 47;
    internal const byte IORING_OP_SENDMSG_ZC = 48;
    internal const byte IORING_OP_READV = 1;
    internal const byte IORING_OP_FSYNC = 3;
    internal const byte IORING_OP_READ_FIXED = 4;
    internal const byte IORING_OP_WRITE_FIXED = 5;
    internal const byte IORING_OP_SYNC_FILE_RANGE = 8;
    internal const byte IORING_OP_TIMEOUT_REMOVE = 12;
    internal const byte IORING_OP_LINK_TIMEOUT = 15;
    internal const byte IORING_OP_FALLOCATE = 17;
    internal const byte IORING_OP_OPENAT = 18;
    internal const byte IORING_OP_FILES_UPDATE = 20;
    internal const byte IORING_OP_STATX = 21;
    internal const byte IORING_OP_FADVISE = 24;
    internal const byte IORING_OP_MADVISE = 25;
    internal const byte IORING_OP_OPENAT2 = 28;
    internal const byte IORING_OP_EPOLL_CTL = 29;
    internal const byte IORING_OP_PROVIDE_BUFFERS = 31;
    internal const byte IORING_OP_REMOVE_BUFFERS = 32;
    internal const byte IORING_OP_TEE = 33;
    internal const byte IORING_OP_RENAMEAT = 35;
    internal const byte IORING_OP_UNLINKAT = 36;
    internal const byte IORING_OP_MKDIRAT = 37;
    internal const byte IORING_OP_SYMLINKAT = 38;
    internal const byte IORING_OP_LINKAT = 39;

    internal static string OpToStr(byte op)
    {
        switch (op)
        {
            case IORING_OP_NOP:
                return "NOP";
            case IORING_OP_READV:
                return "READV";
            case IORING_OP_WRITEV:
                return "WRITEV";
            case IORING_OP_FSYNC:
                return "FSYNC";
            case IORING_OP_READ_FIXED:
                return "READ_FIXED";
            case IORING_OP_WRITE_FIXED:
                return "WRITE_FIXED";
            case IORING_OP_POLL_ADD:
                return "POLL_ADD";
            case IORING_OP_POLL_REMOVE:
                return "POLL_REMOVE";
            case IORING_OP_SYNC_FILE_RANGE:
                return "SYNC_FILE_RANGE";
            case IORING_OP_SENDMSG:
                return "SENDMSG";
            case IORING_OP_RECVMSG:
                return "RECVMSG";
            case IORING_OP_TIMEOUT:
                return "TIMEOUT";
            case IORING_OP_TIMEOUT_REMOVE:
                return "TIMEOUT_REMOVE";
            case IORING_OP_ACCEPT:
                return "ACCEPT";
            case IORING_OP_ASYNC_CANCEL:
                return "ASYNC_CANCEL";
            case IORING_OP_LINK_TIMEOUT:
                return "LINK_TIMEOUT";
            case IORING_OP_CONNECT:
                return "CONNECT";
            case IORING_OP_FALLOCATE:
                return "FALLOCATE";
            case IORING_OP_OPENAT:
                return "OPENAT";
            case IORING_OP_CLOSE:
                return "CLOSE";
            case IORING_OP_FILES_UPDATE:
                return "FILES_UPDATE";
            case IORING_OP_STATX:
                return "STATX";
            case IORING_OP_READ:
                return "READ";
            case IORING_OP_WRITE:
                return "WRITE";
            case IORING_OP_FADVISE:
                return "FADVISE";
            case IORING_OP_MADVISE:
                return "MADVISE";
            case IORING_OP_SEND:
                return "SEND";
            case IORING_OP_RECV:
                return "RECV";
            case IORING_OP_OPENAT2:
                return "OPENAT2";
            case IORING_OP_EPOLL_CTL:
                return "EPOLL_CTL";
            case IORING_OP_SPLICE:
                return "SPLICE";
            case IORING_OP_PROVIDE_BUFFERS:
                return "PROVIDE_BUFFERS";
            case IORING_OP_REMOVE_BUFFERS:
                return "REMOVE_BUFFERS";
            case IORING_OP_TEE:
                return "TEE";
            case IORING_OP_SHUTDOWN:
                return "SHUTDOWN";
            case IORING_OP_RENAMEAT:
                return "RENAMEAT";
            case IORING_OP_UNLINKAT:
                return "UNLINKAT";
            case IORING_OP_MKDIRAT:
                return "MKDIRAT";
            case IORING_OP_SYMLINKAT:
                return "SYMLINKAT";
            case IORING_OP_LINKAT:
                return "LINKAT";
            case IORING_OP_SEND_ZC:
                return "SEND_ZC";
            case IORING_OP_SENDMSG_ZC:
                return "SENDMSG_ZC";
            default:
                return FormattableString.Invariant($"[OP CODE {unchecked((sbyte)op)}]");
        }
    }

    private static readonly int[] REQUIRED_IORING_OPS =
    {
        IORING_OP_POLL_ADD,
        IORING_OP_TIMEOUT,
        IORING_OP_ACCEPT,
        IORING_OP_READ,
        IORING_OP_WRITE,
        IORING_OP_POLL_REMOVE,
        IORING_OP_CONNECT,
        IORING_OP_CLOSE,
        IORING_OP_WRITEV,
        IORING_OP_SENDMSG,
        IORING_OP_RECVMSG,
        IORING_OP_ASYNC_CANCEL,
        IORING_OP_RECV,
        IORING_OP_NOP,
        IORING_OP_SHUTDOWN,
        IORING_OP_SEND
    };

    // Linux io_uring_params, including the array offsets from sq_off and cq_off.
    [StructLayout(LayoutKind.Explicit, Size = 120)]
    private struct Parameters
    {
        [FieldOffset(0)] internal uint SqEntries;
        [FieldOffset(4)] internal uint CqEntries;
        [FieldOffset(8)] internal uint Flags;
        [FieldOffset(20)] internal uint Features;
        [FieldOffset(40)] internal int SqHead;
        [FieldOffset(44)] internal int SqTail;
        [FieldOffset(48)] internal int SqMask;
        [FieldOffset(52)] internal int SqRingEntries;
        [FieldOffset(56)] internal int SqFlags;
        [FieldOffset(64)] internal uint SqArray;
        [FieldOffset(80)] internal int CqHead;
        [FieldOffset(84)] internal int CqTail;
        [FieldOffset(88)] internal int CqMask;
        [FieldOffset(92)] internal int CqRingEntries;
        [FieldOffset(100)] internal uint Cqes;
        [FieldOffset(104)] internal int CqFlags;
    }

    // io_uring_buf_reg ends with three reserved 64-bit words.
    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BufferRegistration
    {
        internal ulong RingAddress;
        internal uint RingEntries;
        internal ushort BufferGroup;
        internal ushort Flags;
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringRegister(nint syscall, SafeFileHandle fd, nuint opcode,
        ref BufferRegistration registration, nuint count);

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static extern IntPtr Mmap(IntPtr address, nuint size, int protection, int flags, int fd, long offset);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringSetup(nint syscall, nuint entries, ref Parameters parameters);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringRegister(nint syscall, SafeFileHandle fd, nuint opcode,
        [In, Out] byte[] probe, nuint count);

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static extern IntPtr Mmap(IntPtr address, nuint size, int protection, int flags, SafeFileHandle fd, long offset);

    [DllImport("libc", EntryPoint = "munmap")]
    private static extern int Munmap(IntPtr address, nuint size);

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct ResourceUpdate
    {
        [FieldOffset(0)] internal int Offset;
        [FieldOffset(8)] internal long Data;
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringRegister(nint syscall, SafeFileHandle fd, nuint opcode,
        ref ResourceUpdate update, nuint count);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringRegister(nint syscall, SafeFileHandle fd, nuint opcode, nint arg, nuint count);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringEnter(nint syscall, int fd, int submit, int minComplete, int flags,
        nint signalMask, nuint signalSize);

    internal static int IoUringEnter(int fd, int submit, int minComplete, int flags)
    {
        const int EINTR = 4;
        int error;
        do
        {
            int result = (int)IoUringEnter(SYS_IO_URING_ENTER, fd, submit, minComplete, flags, 0, 8);
            if (result >= 0)
            {
                return result;
            }

            error = Marshal.GetLastPInvokeError();
        } while (error == EINTR);

        return -error;
    }

    internal static int IoUringRegisterEnableRings(SafeFileHandle fd)
    {
        int result = (int)IoUringRegister(SYS_IO_URING_REGISTER, fd, IORING_REGISTER_ENABLE_RINGS, 0, 0);
        return result < 0 ? -Marshal.GetLastPInvokeError() : result;
    }

    internal static int IoUringRegisterRingFds(SafeFileHandle fd)
    {
        var update = new ResourceUpdate { Offset = -1, Data = fd.DangerousGetHandle() };
        return IoUringRegister(SYS_IO_URING_REGISTER, fd, IORING_REGISTER_RING_FDS, ref update, 1) == 1
            ? update.Offset : -1;
    }

    [DllImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    private static extern int BlockingEventFd(uint initialValue, int flags);

    [DllImport("libc", EntryPoint = "eventfd_write", SetLastError = true)]
    private static extern int EventFdWrite0(SafeFileHandle fd, long value);

    internal static SafeFileHandle NewBlockingEventFd()
    {
        const int EFD_CLOEXEC = 0x80000;
        int fd = BlockingEventFd(0, EFD_CLOEXEC);
        if (fd < 0)
        {
            throw new IOException("eventfd() failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return new SafeFileHandle(fd, true);
    }

    internal static void EventFdWrite(SafeFileHandle fd, long value)
    {
        const int EINTR = 4;
        while (EventFdWrite0(fd, value) < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != EINTR)
            {
                throw new IOException("eventfd_write() failed", new Win32Exception(error));
            }
        }
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint IoUringRegister(nint syscall, SafeFileHandle fd, nuint opcode,
        [In, Out] int[] values, nuint count);

    internal static int IoUringRegisterIoWqMaxWorkers(SafeFileHandle fd, int bounded, int unbounded)
    {
        int[] values = { bounded, unbounded };
        int res = (int)IoUringRegister(SYS_IO_URING_REGISTER, fd, IORING_REGISTER_IOWQ_MAX_WORKERS, values, 2);
        return res < 0 ? -Marshal.GetLastPInvokeError() : res;
    }

    internal static bool IsRegisterIoWqWorkerSupported(SafeFileHandle fd)
    {
        return IoUringRegisterIoWqMaxWorkers(fd, 0, 0) >= 0;
    }

    internal static uint SetupFlags(bool useSingleIssuer)
    {
        uint flags = IORING_SETUP_R_DISABLED | IORING_SETUP_CLAMP;
        if (IoUring.IsSetupSubmitAllSupported())
        {
            flags |= IORING_SETUP_SUBMIT_ALL;
        }

        if (useSingleIssuer)
        {
            if (IoUring.IsSetupSingleIssuerSupported())
            {
                flags |= IORING_SETUP_SINGLE_ISSUER;
            }

            if (IoUring.IsSetupDeferTaskrunSupported())
            {
                flags |= IORING_SETUP_DEFER_TASKRUN | IORING_SETUP_TASKRUN_FLAG;
            }
        }

        if (IoUring.IsIoringSetupNoSqarraySupported())
        {
            flags |= IORING_SETUP_NO_SQARRAY;
        }

        if (IoUring.IsSetupCqeMixedSupported())
        {
            flags |= IORING_SETUP_CQE_MIXED;
        }

        return flags;
    }

    internal static bool IoUringSetupSupportsFlags(uint flags)
    {
        var parameters = new Parameters { Flags = flags };
        if ((flags & IORING_SETUP_CQSIZE) != 0)
        {
            parameters.CqEntries = 4;
        }

        using var fd = new SafeFileHandle(IoUringSetup(SYS_IO_URING_SETUP, 1, ref parameters), true);
        return !fd.IsInvalid;
    }

    internal static void CheckKernelVersion(Version version)
    {
        if (version < new Version(5, 9) &&
            SystemPropertyUtil.GetBoolean("io.netty.transport.iouring.enforceKernelVersion", true))
        {
            throw new PlatformNotSupportedException("io_uring requires kernel 5.9 or later. Current kernel " + version);
        }
    }

    internal static RingBuffer CreateRingBuffer(int ringSize, uint setupFlags)
    {
        return CreateRingBuffer(ringSize, ringSize * 2, setupFlags);
    }

    internal static RingBuffer CreateRingBuffer(int ringSize, int cqeSize, uint setupFlags)
    {
        ObjectUtil.CheckPositive(ringSize, nameof(ringSize));
        ObjectUtil.CheckPositive(cqeSize, nameof(cqeSize));

        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
        {
            throw new PlatformNotSupportedException("The io_uring bindings support Linux x64 and arm64.");
        }

        var parameters = new Parameters { Flags = setupFlags };
        if ((setupFlags & IORING_SETUP_CQSIZE) != 0)
        {
            parameters.CqEntries = (uint)cqeSize;
        }

        nint fd = IoUringSetup(SYS_IO_URING_SETUP, (nuint)ringSize, ref parameters);
        if (fd < 0)
        {
            throw new IOException("io_uring_setup failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        var ring = new RingBuffer(new SafeFileHandle(fd, true), parameters.Features);
        try
        {
            uint sqSize = checked(parameters.SqArray + parameters.SqEntries * sizeof(uint));
            int cqeLength = (setupFlags & IORING_SETUP_CQE32) == 0 ? CQE_SIZE : CQE32_SIZE;
            uint cqSize = checked(parameters.Cqes + parameters.CqEntries * (uint)cqeLength);
            bool singleMap = (parameters.Features & IORING_FEAT_SINGLE_MMAP) != 0;
            IntPtr sq = ring.Map(singleMap ? Math.Max(sqSize, cqSize) : sqSize, IORING_OFF_SQ_RING);
            IntPtr cq = singleMap ? sq : ring.Map(cqSize, IORING_OFF_CQ_RING);

            IntPtr sqes = ring.Map(checked(parameters.SqEntries * SubmissionQueue.SQE_SIZE), IORING_OFF_SQES);
            if ((parameters.Flags & IORING_SETUP_NO_SQARRAY) == 0)
            {
                IntPtr array = sq + (int)parameters.SqArray;
                for (int index = 0; index < parameters.SqEntries; index++)
                {
                    Marshal.WriteInt32(array, index * sizeof(int), index);
                }
            }

            ring.Submission = new SubmissionQueue(sq + parameters.SqHead, sq + parameters.SqTail,
                Marshal.ReadInt32(sq, parameters.SqMask), Marshal.ReadInt32(sq, parameters.SqRingEntries),
                sq + parameters.SqFlags, sqes, ring.Fd);
            ring.Completion = new CompletionQueue(cq + parameters.CqHead, cq + parameters.CqTail,
                Marshal.ReadInt32(cq, parameters.CqMask), Marshal.ReadInt32(cq, parameters.CqRingEntries),
                cq + parameters.CqFlags, cq + (int)parameters.Cqes, (int)parameters.CqEntries, cqeLength,
                (setupFlags & (IORING_SETUP_CQE32 | IORING_SETUP_CQE_MIXED)) != 0);
            return ring;
        }
        catch
        {
            ring.Dispose();
            throw;
        }
    }

    internal sealed class RingBuffer(SafeFileHandle fd, uint features) : IDisposable
    {
        internal readonly SafeFileHandle Fd = fd;
        internal readonly uint Features = features;
        internal SubmissionQueue Submission;
        internal CompletionQueue Completion;
        private bool _closed;
        private bool _enabled;
        private readonly (IntPtr Address, nuint Size)[] _regions = new (IntPtr, nuint)[3];
        private int _count;

        internal SubmissionQueue IoUringSubmissionQueue()
        {
            return Submission;
        }

        internal CompletionQueue IoUringCompletionQueue()
        {
            return Completion;
        }

        internal void Enable()
        {
            if (!_enabled)
            {
                int result = IoUringRegisterEnableRings(Fd);
                if (result < 0)
                {
                    throw new IOException("io_uring_register failed", new Win32Exception(-result));
                }

                _enabled = true;
            }

            Submission.TryRegisterRingFd();
        }

        internal IntPtr Map(nuint size, long offset)
        {
            IntPtr address = Mmap(IntPtr.Zero, size, PROT_READ_WRITE, MAP_SHARED_POPULATE, Fd, offset);
            if (address == -1)
            {
                throw new IOException("io_uring mmap failed", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            _regions[_count++] = (address, size);
            return address;
        }

        public void Dispose()
        {
            Close();
        }

        internal void Close()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            Submission?.Close();
            Completion?.Close();

            while (_count > 0)
            {
                var region = _regions[--_count];
                Munmap(region.Address, region.Size);
            }

            if (Submission != null && Submission.EnterRingFd != (int)Fd.DangerousGetHandle())
            {
                var update = new ResourceUpdate { Offset = Submission.EnterRingFd };
                IoUringRegister(SYS_IO_URING_REGISTER, Fd, IORING_UNREGISTER_RING_FDS, ref update, 1);
            }

            Fd.Dispose();
        }
    }

    internal static bool IsRegisterBufferRingSupported(SafeFileHandle ringFd, int flags)
    {
        const int entries = 2;
        const short bgid = 1;
        nint result = IoUringRegisterBufRing(ringFd, entries, bgid, flags);
        if (result >= 0)
        {
            IoUringUnRegisterBufRing(ringFd, result, entries, bgid);
            return true;
        }

        return false;
    }

    internal static int IoUringBufRingSize(int entries)
    {
        return checked(entries * SIZEOF_IOURING_BUF);
    }

    internal static nint IoUringRegisterBufRing(SafeFileHandle ringFd, int entries, short bufferGroup, int flags)
    {
        nuint size = checked((nuint)IoUringBufRingSize(entries));
        IntPtr address = Mmap(IntPtr.Zero, size, PROT_READ_WRITE, MAP_PRIVATE_ANONYMOUS, -1, 0);
        if (address == -1)
        {
            return -Marshal.GetLastPInvokeError();
        }

        var registration = new BufferRegistration
        {
            RingAddress = (ulong)address,
            RingEntries = (uint)entries,
            BufferGroup = (ushort)bufferGroup,
            Flags = (ushort)flags
        };

        nint result = IoUringRegister(SYS_IO_URING_REGISTER, ringFd, IORING_REGISTER_PBUF_RING, ref registration, 1);
        if (result < 0)
        {
            Munmap(address, size);
            return result;
        }

        // The tail overlays the reserved field of the first io_uring_buf.
        Marshal.WriteInt16(address, IO_URING_BUFFER_RING_TAIL, 0);
        return address;
    }

    internal static int IoUringUnRegisterBufRing(SafeFileHandle ringFd, nint address, int entries, short bufferGroupId)
    {
        var registration = new BufferRegistration { BufferGroup = (ushort)bufferGroupId };
        nint result = IoUringRegister(SYS_IO_URING_REGISTER, ringFd, IORING_UNREGISTER_PBUF_RING, ref registration, 1);
        if (result < 0)
        {
            return (int)result;
        }

        if (address != 0)
        {
            Munmap(address, checked((nuint)IoUringBufRingSize(entries)));
        }

        return 0;
    }

    internal static IoUringProbe IoUringProbe(SafeFileHandle fd)
    {
        // Linux returns a 16-byte header followed by 8-byte io_uring_probe_op records.
        byte[] values = new byte[16 + 256 * 8];
        if (IoUringRegister(SYS_IO_URING_REGISTER, fd, IORING_REGISTER_PROBE, values, 256) < 0)
        {
            throw new IOException("io_uring_register probe failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return new IoUringProbe(values);
    }

    internal static bool IoUringProbe(IoUringProbe probe, int[] ops)
    {
        IoUringProbeOp[] ioUringProbeOps = probe.Ops;
        if (ioUringProbeOps == null)
        {
            return false;
        }

        foreach (int op in ops)
        {
            if (op > probe.LastOp || (ioUringProbeOps[op].Flags & IO_URING_OP_SUPPORTED) == 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static void CheckAllIOSupported(IoUringProbe probe)
    {
        if (!IoUringProbe(probe, REQUIRED_IORING_OPS))
        {
            throw new NotSupportedException("Not all operations are supported: [" + string.Join(", ", REQUIRED_IORING_OPS) + "]");
        }
    }

    internal static bool IsUnixDomainSocketInqSupported()
    {
        const int SO_INQ = 84;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            UnixSocketOptions.SetInt(socket, LinuxSocketOptions.SolSocket, SO_INQ, 1);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsCqeFSockNonEmptySupported(IoUringProbe probe)
    {
        // IORING_OP_SOCKET was added in the same release (5.19).
        return IoUringProbe(probe, new int[] { IORING_OP_SOCKET });
    }

    internal static bool IsSpliceSupported(IoUringProbe probe)
    {
        return IoUringProbe(probe, new int[] { IORING_OP_SPLICE });
    }

    internal static bool IsSendZcSupported(IoUringProbe probe)
    {
        return IoUringProbe(probe, new int[] { IORING_OP_SEND_ZC });
    }

    internal static bool IsSendmsgZcSupported(IoUringProbe probe)
    {
        return IoUringProbe(probe, new int[] { IORING_OP_SENDMSG_ZC });
    }

    internal static bool IsAcceptMultishotSupported(IoUringProbe probe)
    {
        // IORING_OP_SOCKET was added in the same release (5.19).
        return IoUringProbe(probe, new int[] { IORING_OP_SOCKET });
    }

    internal static bool IsPollAddMultiShotSupported(IoUringProbe probe)
    {
        return IsCqeFSockNonEmptySupported(probe);
    }
}
