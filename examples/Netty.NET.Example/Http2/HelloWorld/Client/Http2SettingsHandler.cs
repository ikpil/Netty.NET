/*
 * Copyright 2014 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version 2.0 (the
 * "License"); you may not use this file except in compliance with the License. You may obtain a
 * copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed under the License
 * is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express
 * or implied. See the License for the specific language governing permissions and limitations under
 * the License.
 */
using System;
using System.Threading.Tasks;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Codec.Http2;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Example.Http2.HelloWorld.Client;

/**
 * Reads the first {@link Http2Settings} object and notifies a {@link io.netty.channel.ChannelPromise}
 */
public class Http2SettingsHandler : SimpleChannelInboundHandler<Http2Settings>
{
    private readonly TaskCompletionSource promise;

    /**
     * Create new instance
     *
     * @param promise Promise object used to notify when first settings are received
     */
    public Http2SettingsHandler(TaskCompletionSource promise)
    {
        this.promise = promise;
    }

    /**
     * Wait for this handler to be added after the upgrade to HTTP/2, and for initial preface
     * handshake to complete.
     *
     * @param timeout Time to wait
     * @param unit {@link java.util.concurrent.TimeUnit} for {@code timeout}
     * @throws Exception if timeout or other failure occurs
     */
    public async Task AwaitSettingsAsync(TimeSpan timeout)
    {
        if (await Task.WhenAny(promise.Task, Task.Delay(timeout)) != promise.Task)
        {
            throw new InvalidOperationException("Timed out waiting for settings");
        }

        if (!promise.Task.IsCompletedSuccessfully)
        {
            Exception cause = promise.Task.IsCanceled ? new TaskCanceledException(promise.Task)
                    : promise.Task.Exception.InnerException;
            throw new Exception(ThrowableUtil.ThrowableToString(cause), cause);
        }
    }

    protected override void ChannelRead0(IChannelHandlerContext ctx, Http2Settings msg)
    {
        promise.SetResult();

        // Only care about the first settings message
        ctx.Pipeline().Remove(this);
    }
}
