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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

// Tests Linux ring availability independently of the managed NIO event loop.
internal static class IoUring
{
    private static readonly Exception UNAVAILABILITY_CAUSE;
    private static readonly bool IORING_SETUP_SUBMIT_ALL_SUPPORTED;
    private static readonly bool IORING_SETUP_CQ_SIZE_SUPPORTED;
    private static readonly bool IORING_ENTER_NO_IOWAIT_ENABLED;
    private static readonly bool IORING_CQE_F_SOCK_NONEMPTY_SUPPORTED;
    private static readonly bool IORING_SPLICE_SUPPORTED;
    private static readonly bool IORING_SEND_ZC_SUPPORTED;
    private static readonly bool IORING_SENDMSG_ZC_SUPPORTED;
    private static readonly bool IORING_ACCEPT_MULTISHOT_SUPPORTED;
    private static readonly bool IORING_POLL_ADD_MULTISHOT_SUPPORTED;
    private static readonly bool IORING_REGISTER_BUFFER_RING_SUPPORTED;

    static IoUring()
    {
        try
        {
            if (SystemPropertyUtil.GetBoolean("io.netty.transport.noNative", false))
            {
                throw new NotSupportedException("Native transport was explicitly disabled by io.netty.transport.noNative.");
            }

            if (!OperatingSystem.IsLinux())
            {
                throw new PlatformNotSupportedException("io_uring requires Linux.");
            }

            Native.CheckKernelVersion(Environment.OSVersion.Version);
            using var ring = Native.CreateRingBuffer(1, 0);
            if ((ring.Features & Native.IORING_FEAT_SUBMIT_STABLE) == 0)
            {
                throw new NotSupportedException("IORING_FEAT_SUBMIT_STABLE not supported!");
            }

            IoUringProbe ioUringProbe = Native.IoUringProbe(ring.Fd);
            Native.CheckAllIOSupported(ioUringProbe);
            IORING_CQE_F_SOCK_NONEMPTY_SUPPORTED = Native.IsCqeFSockNonEmptySupported(ioUringProbe);
            IORING_SPLICE_SUPPORTED = Native.IsSpliceSupported(ioUringProbe);
            IORING_SEND_ZC_SUPPORTED = Native.IsSendZcSupported(ioUringProbe);
            IORING_SENDMSG_ZC_SUPPORTED = Native.IsSendmsgZcSupported(ioUringProbe);
            IORING_ACCEPT_MULTISHOT_SUPPORTED = Native.IsAcceptMultishotSupported(ioUringProbe);
            IORING_POLL_ADD_MULTISHOT_SUPPORTED = Native.IsPollAddMultiShotSupported(ioUringProbe);
            IORING_REGISTER_BUFFER_RING_SUPPORTED = Native.IsRegisterBufferRingSupported(ring.Fd, 0);
            IORING_SETUP_SUBMIT_ALL_SUPPORTED = Native.IoUringSetupSupportsFlags(Native.IORING_SETUP_SUBMIT_ALL);
            IORING_SETUP_CQ_SIZE_SUPPORTED = Native.IoUringSetupSupportsFlags(Native.IORING_SETUP_CQSIZE);
            IORING_ENTER_NO_IOWAIT_ENABLED = (ring.Features & Native.IORING_FEAT_NO_IOWAIT) != 0 &&
                SystemPropertyUtil.GetBoolean("io.netty.iouring.enterNoIoWaitEnabled", false);
        }
        catch (Exception cause)
        {
            UNAVAILABILITY_CAUSE = cause;
        }
    }

    internal static nint MemoryAddress(ByteBuf buffer)
    {
        if (BufferMemoryLease.TryGetAddress(buffer.AsMemory(0, buffer.Capacity()), out nint address))
        {
            return address;
        }

        throw new NotSupportedException("A buffer ring requires stable direct memory.");
    }

    internal static bool IsSetupSubmitAllSupported()
    {
        return IORING_SETUP_SUBMIT_ALL_SUPPORTED;
    }

    internal static bool IsSetupCqeSizeSupported()
    {
        return IORING_SETUP_CQ_SIZE_SUPPORTED;
    }

    internal static bool IsIoringEnterNoIoWaitEnabled()
    {
        return IORING_ENTER_NO_IOWAIT_ENABLED;
    }

    internal static bool IsAvailable()
    {
        return UNAVAILABILITY_CAUSE == null;
    }

    internal static bool IsCqeFSockNonEmptySupported()
    {
        return IORING_CQE_F_SOCK_NONEMPTY_SUPPORTED;
    }

    internal static bool IsSpliceSupported()
    {
        return IORING_SPLICE_SUPPORTED;
    }

    internal static bool IsSendZcSupported()
    {
        return IORING_SEND_ZC_SUPPORTED;
    }

    internal static bool IsSendmsgZcSupported()
    {
        return IORING_SENDMSG_ZC_SUPPORTED;
    }

    internal static bool IsAcceptMultishotSupported()
    {
        return IORING_ACCEPT_MULTISHOT_SUPPORTED;
    }

    internal static bool IsPollAddMultishotSupported()
    {
        return IORING_POLL_ADD_MULTISHOT_SUPPORTED;
    }

    internal static bool IsRegisterBufferRingSupported()
    {
        return IORING_REGISTER_BUFFER_RING_SUPPORTED;
    }

    internal static void EnsureAvailability()
    {
        if (UNAVAILABILITY_CAUSE != null)
        {
            throw new PlatformNotSupportedException("io_uring support is not available.", UNAVAILABILITY_CAUSE);
        }
    }

    internal static Exception UnavailabilityCause()
    {
        return UNAVAILABILITY_CAUSE;
    }
}
