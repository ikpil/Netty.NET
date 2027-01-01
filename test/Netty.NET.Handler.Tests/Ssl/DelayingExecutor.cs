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
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Netty.NET.Handler.Tests.Ssl;

internal sealed class DelayingExecutor
{
    private readonly List<Task> _tasks = new();

    internal void Execute(Action command)
    {
        // Add jitter before running the delegated task on the CLR thread pool.
        int delay = Random.Shared.Next(100);
        _tasks.Add(Task.Run(async () =>
        {
            await Task.Delay(delay).ConfigureAwait(false);
            command();
        }));
    }

    internal async Task ShutdownAndAwaitTermination(TimeSpan timeout)
    {
        await Task.WhenAll(_tasks).WaitAsync(timeout);
    }
}
