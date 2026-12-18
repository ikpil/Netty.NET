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
    private const int IO_URING_OP_SUPPORTED = 1;
    private const uint IORING_FEAT_SINGLE_MMAP = 1;
    internal const uint IORING_FEAT_SUBMIT_STABLE = 1 << 2;
    private const int IORING_OFF_SQ_RING = 0;
    private const int IORING_OFF_CQ_RING = 0x8000000;
    private const int IORING_OFF_SQES = 0x10000000;
    private const int PROT_READ_WRITE = 3;
    private const int MAP_SHARED_POPULATE = 0x8001;

    private enum Opcode : byte
    {
        Nop = 0,
        WriteV = 2,
        PollAdd = 6,
        PollRemove = 7,
        SendMsg = 9,
        RecvMsg = 10,
        Timeout = 11,
        Accept = 13,
        AsyncCancel = 14,
        Connect = 16,
        Close = 19,
        Read = 22,
        Write = 23,
        Send = 26,
        Recv = 27,
        Shutdown = 34
    }

    private static readonly Opcode[] RequiredIoRingOps =
    {
        Opcode.PollAdd, Opcode.Timeout, Opcode.Accept, Opcode.Read, Opcode.Write,
        Opcode.PollRemove, Opcode.Connect, Opcode.Close, Opcode.WriteV, Opcode.SendMsg,
        Opcode.RecvMsg, Opcode.AsyncCancel, Opcode.Recv, Opcode.Nop, Opcode.Shutdown, Opcode.Send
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

    internal static RingBuffer CreateRingBuffer(int entries, uint setupFlags)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entries);
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
        {
            throw new PlatformNotSupportedException("The io_uring bindings support Linux x64 and arm64.");
        }

        var parameters = new Parameters { Flags = setupFlags };
        nint fd = IoUringSetup(SYS_IO_URING_SETUP, (nuint)entries, ref parameters);
        if (fd < 0)
        {
            throw new IOException("io_uring_setup failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        var ring = new RingBuffer(new SafeFileHandle(fd, true), parameters.Features);
        try
        {
            uint sqSize = checked(parameters.SqArray + parameters.SqEntries * sizeof(uint));
            uint cqSize = checked(parameters.Cqes + parameters.CqEntries * 16);
            bool singleMap = (parameters.Features & IORING_FEAT_SINGLE_MMAP) != 0;
            ring.Map(singleMap ? Math.Max(sqSize, cqSize) : sqSize, IORING_OFF_SQ_RING);
            if (!singleMap)
            {
                ring.Map(cqSize, IORING_OFF_CQ_RING);
            }

            ring.Map(checked(parameters.SqEntries * 64), IORING_OFF_SQES);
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
        private readonly (IntPtr Address, nuint Size)[] _regions = new (IntPtr, nuint)[3];
        private int _count;

        internal void Map(nuint size, long offset)
        {
            IntPtr address = Mmap(IntPtr.Zero, size, PROT_READ_WRITE, MAP_SHARED_POPULATE, Fd, offset);
            if (address == -1)
            {
                throw new IOException("io_uring mmap failed", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            _regions[_count++] = (address, size);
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

    internal static byte[] IoUringProbe(SafeFileHandle fd)
    {
        // io_uring_probe has a 16-byte header followed by 8-byte io_uring_probe_op records.
        byte[] probe = new byte[16 + 256 * 8];
        if (IoUringRegister(SYS_IO_URING_REGISTER, fd, IORING_REGISTER_PROBE, probe, 256) < 0)
        {
            throw new IOException("io_uring_register probe failed", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return probe;
    }

    internal static void CheckAllIOSupported(byte[] probe)
    {
        int lastOp = probe[0];
        int opsLen = probe[1];
        foreach (Opcode opcode in RequiredIoRingOps)
        {
            int op = (int)opcode;
            if (op > lastOp || op >= opsLen || (BitConverter.ToUInt16(probe, 16 + op * 8 + 2) & IO_URING_OP_SUPPORTED) == 0)
            {
                throw new NotSupportedException("Required io_uring operation is unavailable: " + opcode);
            }
        }
    }
}
