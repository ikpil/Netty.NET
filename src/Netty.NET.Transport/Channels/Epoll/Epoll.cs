/*
 * Copyright 2014 The Netty Project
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
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Transport.Channels.Epoll;

// Availability of the Linux primitives. NioIoHandler still uses Socket.Select.
internal static class Epoll
{
    private static readonly Exception UNAVAILABILITY_CAUSE;

    static Epoll()
    {
        Exception cause = null;
        if (SystemPropertyUtil.GetBoolean("io.netty.transport.noNative", false))
        {
            cause = new NotSupportedException("Native transport was explicitly disabled by io.netty.transport.noNative.");
        }
        else if (!OperatingSystem.IsLinux())
        {
            cause = new PlatformNotSupportedException("epoll requires Linux.");
        }
        else
        {
            try
            {
                using var epollFd = Native.NewEpollCreate();
                using var eventFd = Native.NewEventFd();
            }
            catch (Exception e)
            {
                cause = e;
            }
        }

        if (cause != null)
        {
            var logger = InternalLoggerFactory.GetInstance(typeof(Epoll));
            if (logger.IsTraceEnabled())
            {
                logger.Debug("Epoll support is not available", cause);
            }
            else if (logger.IsDebugEnabled())
            {
                logger.Debug("Epoll support is not available: {}", cause.Message);
            }
        }

        UNAVAILABILITY_CAUSE = cause;
    }

    internal static bool IsAvailable()
    {
        return UNAVAILABILITY_CAUSE == null;
    }

    internal static void EnsureAvailability()
    {
        if (UNAVAILABILITY_CAUSE != null)
        {
            throw new PlatformNotSupportedException("Epoll support is not available.", UNAVAILABILITY_CAUSE);
        }
    }

    internal static Exception UnavailabilityCause()
    {
        return UNAVAILABILITY_CAUSE;
    }
}
