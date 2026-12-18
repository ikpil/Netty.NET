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
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

internal static class Native
{
    private const int SYS_IO_URING_SETUP = 425;
    private const int SYS_IO_URING_REGISTER = 427;
    private const int IORING_REGISTER_PROBE = 8;
    private const int IORING_REGISTER_PBUF_RING = 22;
    private const int IORING_UNREGISTER_PBUF_RING = 23;
    internal const uint IORING_SETUP_CQSIZE = 1 << 3;
    private const uint IORING_SETUP_NO_SQARRAY = 1 << 16;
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
        [FieldOffset(64)] internal uint SqArray;
        [FieldOffset(100)] internal uint Cqes;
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

        var ring = new RingBuffer(new SafeFileHandle(fd, true), parameters.Features, (int)parameters.CqEntries);
        try
        {
            uint sqSize = checked(parameters.SqArray + parameters.SqEntries * sizeof(uint));
            uint cqSize = checked(parameters.Cqes + parameters.CqEntries * 16);
            bool singleMap = (parameters.Features & IORING_FEAT_SINGLE_MMAP) != 0;
            IntPtr sq = ring.Map(singleMap ? Math.Max(sqSize, cqSize) : sqSize, IORING_OFF_SQ_RING);
            if (!singleMap)
            {
                ring.Map(cqSize, IORING_OFF_CQ_RING);
            }

            ring.Map(checked(parameters.SqEntries * 64), IORING_OFF_SQES);
            if ((parameters.Flags & IORING_SETUP_NO_SQARRAY) == 0)
            {
                IntPtr array = sq + (int)parameters.SqArray;
                for (int index = 0; index < parameters.SqEntries; index++)
                {
                    Marshal.WriteInt32(array, index * sizeof(int), index);
                }
            }

            return ring;
        }
        catch
        {
            ring.Dispose();
            throw;
        }
    }

    internal sealed class RingBuffer(SafeFileHandle fd, uint features, int completionQueueCapacity) : IDisposable
    {
        internal readonly SafeFileHandle Fd = fd;
        internal readonly uint Features = features;
        internal readonly int CompletionQueueCapacity = completionQueueCapacity;
        private readonly (IntPtr Address, nuint Size)[] _regions = new (IntPtr, nuint)[3];
        private int _count;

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
            while (_count > 0)
            {
                var region = _regions[--_count];
                Munmap(region.Address, region.Size);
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
