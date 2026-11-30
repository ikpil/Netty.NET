/*
 * Copyright 2023 The Netty Project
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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Compression;

internal sealed class EncoderUtil
{
    private const int THREAD_POOL_DELAY_SECONDS = 10;

    internal static Task CloseAfterFinishEncode(IChannelHandlerContext ctx, Task finishFuture,
                                                CancellationToken cancellationToken)
    {
        if (!finishFuture.IsCompleted)
        {
            TaskCompletionSource promise = new TaskCompletionSource();
            // Ensure the channel is closed even if the write operation completes in time.
            CancellationTokenSource future = new CancellationTokenSource();
            _ = ctx.Executor().ScheduleAsync(() =>
            {
                Close(ctx, promise, cancellationToken);
            }, TimeSpan.FromSeconds(THREAD_POOL_DELAY_SECONDS), future.Token);

            _ = finishFuture.ContinueWith(f =>
            {
                // Cancel the scheduled timeout.
                future.Cancel();

                if (!promise.Task.IsCompleted)
                {
                    Close(ctx, promise, cancellationToken);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return promise.Task;
        }
        else
        {
            return ctx.CloseAsync(cancellationToken);
        }
    }

    private static void Close(IChannelHandlerContext ctx, TaskCompletionSource promise,
                              CancellationToken cancellationToken)
    {
        _ = ctx.CloseAsync(cancellationToken).ContinueWith(static (close, state) =>
                ((TaskCompletionSource) state).TrySetFromTask(close), promise,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private EncoderUtil()
    {
    }
}
