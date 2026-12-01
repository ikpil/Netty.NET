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
using Netty.NET.Common.Internal;

namespace Netty.NET.Common.Concurrent;

/// <summary>
/// The failure of the termination future of executors that cannot be terminated.
/// </summary>
internal sealed class StacklessUnsupportedOperationException : NotSupportedException
{
    private string _stackTrace;

    private StacklessUnsupportedOperationException()
    {
    }

    // Preserve the synthetic frame when the CLR later throws the failure.
    public override string StackTrace
    {
        get
        {
            return _stackTrace ?? base.StackTrace;
        }
    }

    // Awaiting a faulted Task can capture caller frames. A weak cache allows those frames to be collected
    // while the singleton lives and preserves task identity for callers still holding the failure.
    internal static Task GetTerminationTask(WeakReference<Task> cache, Type executorType)
    {
        lock (cache)
        {
            if (!cache.TryGetTarget(out Task task))
            {
                var cause = ThrowableUtil.UnknownStackTrace(
                    new StacklessUnsupportedOperationException(), executorType, "terminationFuture");
                cause._stackTrace = cause.StackTrace;

                task = Task.FromException(cause);
                cache.SetTarget(task);
            }

            return task;
        }
    }
}
