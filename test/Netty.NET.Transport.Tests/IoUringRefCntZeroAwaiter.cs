/*
 * Copyright 2026 The Netty Project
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
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Transport.Tests;

internal static class IoUringRefCntZeroAwaiter
{
    internal static async Task<bool> AwaitRefCntZero(IChannel channel, IReferenceCounted referenceCounted, TimeSpan timeout)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.EventLoop().Execute(Check);

        try
        {
            await released.Task.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }

        void Check()
        {
            if (referenceCounted.RefCnt() == 0)
            {
                released.TrySetResult();
            }
            else
            {
                _ = channel.EventLoop().ScheduleAsync(Check, TimeSpan.FromMilliseconds(10));
            }
        }
    }
}
