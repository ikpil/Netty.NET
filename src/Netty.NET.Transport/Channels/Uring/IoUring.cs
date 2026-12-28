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
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Transport.Channels.Uring;

// Tests Linux ring availability independently of the managed NIO event loop.
internal static class IoUring
{
    private static readonly Exception UNAVAILABILITY_CAUSE;
    internal const int DISABLE_SETUP_CQ_SIZE = -1;
    internal static readonly int NUM_ELEMENTS_IOVEC = SystemPropertyUtil.GetInt(
            "io.netty.iouring.numElementsIoVec", 10 * IovArray.IOV_MAX);
    internal static readonly int DEFAULT_RING_SIZE;
    internal static readonly int DEFAULT_CQ_SIZE;
    internal static readonly int DEFAULT_PENDING_OPS_INITIAL_CAPACITY;
    private static readonly bool IORING_REGISTER_IOWQ_MAX_WORKERS_SUPPORTED;
    private static readonly bool IORING_REGISTER_BUFFER_RING_INC_SUPPORTED;
    private static readonly bool IORING_SETUP_CQE_MIXED_SUPPORTED;
    private static readonly bool IORING_SETUP_SINGLE_ISSUER_SUPPORTED;
    private static readonly bool IORING_SETUP_DEFER_TASKRUN_SUPPORTED;
    private static readonly bool IORING_SETUP_NO_SQARRAY_SUPPORTED;
    private static readonly bool IORING_SETUP_SUBMIT_ALL_SUPPORTED;
    private static readonly bool IORING_SETUP_CQ_SIZE_SUPPORTED;
    private static readonly bool IORING_ENTER_NO_IOWAIT_ENABLED;
    private static readonly bool UNIX_DOMAIN_SOCKET_INQ_SUPPORTED;
    private static readonly bool IORING_CQE_F_SOCK_NONEMPTY_SUPPORTED;
    private static readonly bool IORING_SPLICE_SUPPORTED;
    private static readonly bool IORING_SEND_ZC_SUPPORTED;
    private static readonly bool IORING_SENDMSG_ZC_SUPPORTED;
    private static readonly bool IORING_ACCEPT_NO_WAIT_SUPPORTED;
    private static readonly bool IORING_POLL_ADD_MULTISHOT_ENABLED;
    private static readonly bool IORING_ACCEPT_MULTISHOT_SUPPORTED;
    private static readonly bool IORING_RECV_MULTISHOT_ENABLED;
    private static readonly bool IORING_RECVSEND_BUNDLE_SUPPORTED;
    private static readonly bool IORING_RECVSEND_BUNDLE_ENABLED;
    private static readonly bool IORING_ACCEPT_MULTISHOT_ENABLED;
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
            UNIX_DOMAIN_SOCKET_INQ_SUPPORTED = Native.IsUnixDomainSocketInqSupported();
            IORING_CQE_F_SOCK_NONEMPTY_SUPPORTED = Native.IsCqeFSockNonEmptySupported(ioUringProbe);
            IORING_SPLICE_SUPPORTED = Native.IsSpliceSupported(ioUringProbe);
            IORING_SEND_ZC_SUPPORTED = Native.IsSendZcSupported(ioUringProbe);
            IORING_SENDMSG_ZC_SUPPORTED = Native.IsSendmsgZcSupported(ioUringProbe);
            IORING_RECVSEND_BUNDLE_SUPPORTED = (ring.Features & Native.IORING_FEAT_RECVSEND_BUNDLE) != 0;
            IORING_ACCEPT_NO_WAIT_SUPPORTED = IORING_RECVSEND_BUNDLE_SUPPORTED;
            IORING_ACCEPT_MULTISHOT_SUPPORTED = Native.IsAcceptMultishotSupported(ioUringProbe);
            IORING_POLL_ADD_MULTISHOT_SUPPORTED = Native.IsPollAddMultiShotSupported(ioUringProbe);
            IORING_REGISTER_BUFFER_RING_SUPPORTED = Native.IsRegisterBufferRingSupported(ring.Fd, 0);
            IORING_REGISTER_BUFFER_RING_INC_SUPPORTED = Native.IsRegisterBufferRingSupported(ring.Fd, Native.IOU_PBUF_RING_INC);
            IORING_REGISTER_IOWQ_MAX_WORKERS_SUPPORTED = Native.IsRegisterIoWqWorkerSupported(ring.Fd);
            IORING_SETUP_CQE_MIXED_SUPPORTED = Native.IoUringSetupSupportsFlags(
                Native.IORING_SETUP_CQE_MIXED);
            IORING_SETUP_SINGLE_ISSUER_SUPPORTED = Native.IoUringSetupSupportsFlags(
                Native.IORING_SETUP_SINGLE_ISSUER);
            IORING_SETUP_DEFER_TASKRUN_SUPPORTED = Native.IoUringSetupSupportsFlags(
                Native.IORING_SETUP_SINGLE_ISSUER | Native.IORING_SETUP_DEFER_TASKRUN);
            IORING_SETUP_NO_SQARRAY_SUPPORTED = Native.IoUringSetupSupportsFlags(
                Native.IORING_SETUP_NO_SQARRAY);
            IORING_SETUP_SUBMIT_ALL_SUPPORTED = Native.IoUringSetupSupportsFlags(Native.IORING_SETUP_SUBMIT_ALL);
            IORING_SETUP_CQ_SIZE_SUPPORTED = Native.IoUringSetupSupportsFlags(Native.IORING_SETUP_CQSIZE);
            IORING_ENTER_NO_IOWAIT_ENABLED = (ring.Features & Native.IORING_FEAT_NO_IOWAIT) != 0 &&
                SystemPropertyUtil.GetBoolean("io.netty.iouring.enterNoIoWaitEnabled", false);
        }
        catch (Exception cause)
        {
            UNAVAILABILITY_CAUSE = cause;
        }

        IORING_POLL_ADD_MULTISHOT_ENABLED = IORING_POLL_ADD_MULTISHOT_SUPPORTED &&
            SystemPropertyUtil.GetBoolean("io.netty.iouring.pollAddMultishotEnabled", true);
        IORING_RECV_MULTISHOT_ENABLED = IsRecvMultishotSupported() &&
            SystemPropertyUtil.GetBoolean("io.netty.iouring.recvMultiShotEnabled", true);
        // Netty disables bundles by default due to a kernel bug.
        IORING_RECVSEND_BUNDLE_ENABLED = IsRecvsendBundleSupported() &&
            SystemPropertyUtil.GetBoolean("io.netty.iouring.recvsendBundleEnabled", false);
        IORING_ACCEPT_MULTISHOT_ENABLED = IORING_ACCEPT_MULTISHOT_SUPPORTED &&
            SystemPropertyUtil.GetBoolean("io.netty.iouring.acceptMultiShotEnabled", true);
        DEFAULT_RING_SIZE = Math.Max(16, SystemPropertyUtil.GetInt("io.netty.iouring.ringSize", 128));
        int capacity = SystemPropertyUtil.GetInt("io.netty.iouring.pendingOpsInitialCapacity", DEFAULT_RING_SIZE);
        if (capacity <= 0)
        {
            int configured = capacity;
            capacity = MathUtil.SafeFindNextPositivePowerOfTwo(DEFAULT_RING_SIZE);
            InternalLoggerFactory.GetInstance(typeof(IoUring)).Warn(
                "Invalid value {} for -Dio.netty.iouring.pendingOpsInitialCapacity; using {} instead.", configured, capacity);
        }
        else if ((capacity & (capacity - 1)) != 0)
        {
            int configured = capacity;
            capacity = MathUtil.SafeFindNextPositivePowerOfTwo(capacity);
            InternalLoggerFactory.GetInstance(typeof(IoUring)).Warn(
                "Rounding -Dio.netty.iouring.pendingOpsInitialCapacity from {} up to {}.", configured, capacity);
        }

        DEFAULT_PENDING_OPS_INITIAL_CAPACITY = capacity;
        DEFAULT_CQ_SIZE = IORING_SETUP_CQ_SIZE_SUPPORTED
            ? Math.Max(DEFAULT_RING_SIZE, SystemPropertyUtil.GetInt("io.netty.iouring.cqSize", 4096))
            : DISABLE_SETUP_CQ_SIZE;
    }

    internal static bool IsSetupCqeMixedSupported()
    {
        return IORING_SETUP_CQE_MIXED_SUPPORTED;
    }

    internal static bool IsSetupSingleIssuerSupported()
    {
        return IORING_SETUP_SINGLE_ISSUER_SUPPORTED;
    }

    internal static bool IsSetupDeferTaskrunSupported()
    {
        return IORING_SETUP_DEFER_TASKRUN_SUPPORTED;
    }

    internal static bool IsIoringSetupNoSqarraySupported()
    {
        return IORING_SETUP_NO_SQARRAY_SUPPORTED;
    }

    internal static bool IsRegisterIowqMaxWorkersSupported()
    {
        return IORING_REGISTER_IOWQ_MAX_WORKERS_SUPPORTED;
    }

    internal static bool IsRegisterBufferRingIncSupported()
    {
        return IORING_REGISTER_BUFFER_RING_INC_SUPPORTED;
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

    private static readonly int TcpFastOpen = ReadTcpFastOpen();

    private static int ReadTcpFastOpen()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                return int.TryParse(System.IO.File.ReadAllText("/proc/sys/net/ipv4/tcp_fastopen"), out int value)
                        ? value : 0;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // procfs may be unavailable in a container.
            }
        }

        return 0;
    }

    internal static bool IsTcpFastOpenClientSideAvailable()
    {
        return IsAvailable() && (TcpFastOpen & 1) != 0;
    }

    internal static bool IsTcpFastOpenServerSideAvailable()
    {
        return IsAvailable() && (TcpFastOpen & 2) != 0;
    }

    internal static bool IsAvailable()
    {
        return UNAVAILABILITY_CAUSE == null;
    }

    internal static bool IsUnixDomainSocketInqSupported()
    {
        return UNIX_DOMAIN_SOCKET_INQ_SUPPORTED;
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

    internal static bool IsAcceptNoWaitSupported()
    {
        return IORING_ACCEPT_NO_WAIT_SUPPORTED;
    }

    public static bool IsPollAddMultishotEnabled()
    {
        return IORING_POLL_ADD_MULTISHOT_ENABLED;
    }

    internal static bool IsRecvMultishotSupported()
    {
        // IORING_RECV_MULTISHOT was introduced with IORING_SETUP_SINGLE_ISSUER.
        return IORING_SETUP_SINGLE_ISSUER_SUPPORTED;
    }

    internal static bool IsRecvsendBundleSupported()
    {
        return IORING_RECVSEND_BUNDLE_SUPPORTED;
    }

    public static bool IsRecvMultishotEnabled()
    {
        return IORING_RECV_MULTISHOT_ENABLED;
    }

    public static bool IsRecvsendBundleEnabled()
    {
        return IORING_RECVSEND_BUNDLE_ENABLED;
    }

    public static bool IsAcceptMultishotEnabled()
    {
        return IORING_ACCEPT_MULTISHOT_ENABLED;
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
