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
using System.Collections.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Tests.Ssl;

public class SilenceExceptionHandler : ChannelInboundHandlerAdapter
{
    private readonly ConcurrentQueue<Predicate<Exception>> rules;

    public SilenceExceptionHandler()
    {
        this.rules = new ConcurrentQueue<Predicate<Exception>>();
    }

    public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
    {
        foreach (Predicate<Exception> rule in rules)
        {
            if (rule(cause))
            {
                return;
            }
        }

        ctx.FireExceptionCaught(cause);
    }

    public SilenceExceptionHandler RootCauseInstanceOf(Type type)
    {
        rules.Enqueue(thr =>
        {
            Exception root = thr;

            while (root.InnerException != null)
            {
                root = root.InnerException;
            }

            return type.IsInstanceOfType(root);
        });
        return this;
    }

    public SilenceExceptionHandler MessageContains(string message)
    {
        rules.Enqueue(thr =>
        {
            return thr.Message.Contains(message);
        });
        return this;
    }
}
