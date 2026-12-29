/*
 * Copyright 2012 The Netty Project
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
using Netty.NET.Common;

namespace Netty.NET.Transport.Channels;

/// <summary>A reusable, non-awaitable write promise. Failures go to the registered channel's pipeline.</summary>
public sealed class VoidChannelPromise
{
    private readonly IChannel _channel;

    internal VoidChannelPromise(IChannel channel)
    {
        _channel = channel;
    }

    public IChannel Channel()
    {
        return _channel;
    }

    public bool IsVoid()
    {
        return true;
    }

    public bool TryFailure(Exception cause)
    {
        if (_channel.IsRegistered())
        {
            _channel.Pipeline().FireExceptionCaught(cause);
        }

        return false;
    }

    internal VoidChannelPromise Observe(Task write)
    {
        if (!write.IsCompletedSuccessfully)
        {
            _ = write.ContinueWith(static (completed, state) =>
            {
                if (completed.IsFaulted)
                {
                    ((VoidChannelPromise)state).TryFailure(completed.Exception.InnerException);
                }
            }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return this;
    }
}

public static class ChannelOutboundInvokerExtensions
{
    private static readonly AttributeKey<VoidChannelPromise> VoidPromiseKey =
        AttributeKey<VoidChannelPromise>.ValueOf(typeof(VoidChannelPromise), "voidPromise");

    public static VoidChannelPromise VoidPromise(this IChannelOutboundInvoker invoker)
    {
        IChannel channel = Channel(invoker);
        var attribute = channel.Attr(VoidPromiseKey);
        VoidChannelPromise promise = attribute.Get();
        if (promise != null)
        {
            return promise;
        }

        promise = new VoidChannelPromise(channel);
        return attribute.SetIfAbsent(promise) ?? promise;
    }

    public static VoidChannelPromise Write(this IChannelOutboundInvoker invoker, object msg, VoidChannelPromise promise)
    {
        ValidateWrite(invoker, msg, promise);
        return promise.Observe(invoker.WriteAsync(msg));
    }

    public static VoidChannelPromise WriteAndFlush(this IChannelOutboundInvoker invoker, object msg, VoidChannelPromise promise)
    {
        ValidateWrite(invoker, msg, promise);
        return promise.Observe(invoker.WriteAndFlushAsync(msg));
    }

    private static void ValidateWrite(IChannelOutboundInvoker invoker, object msg, VoidChannelPromise promise)
    {
        ArgumentNullException.ThrowIfNull(msg);
        if (promise == null || !ReferenceEquals(promise.Channel(), Channel(invoker)))
        {
            ReferenceCountUtil.Release(msg);
            ArgumentNullException.ThrowIfNull(promise);
            throw new ArgumentException("promise.channel does not match", nameof(promise));
        }
    }

    private static IChannel Channel(IChannelOutboundInvoker invoker)
    {
        return invoker switch
        {
            IChannel channel => channel,
            IChannelPipeline pipeline => pipeline.Channel(),
            IChannelHandlerContext context => context.Channel(),
            _ => throw new ArgumentException("Expected a channel, pipeline or handler context.", nameof(invoker))
        };
    }
}
