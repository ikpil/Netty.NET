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

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

public class IoUringRegisterTest : AbstractSocketTest
{
    protected override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        return IoUringSocketTestPermutation.INSTANCE.Socket();
    }

    [Fact(Timeout = 30000)]
    public async Task TestDeregisterRegisterSameEventLoop()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, (sb, cb) => TestDeregisterRegister(sb, cb, true, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestDeregisterRegisterDifferentEventLoop()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, (sb, cb) => TestDeregisterRegister(sb, cb, false, token));
    }

    private static async Task TestDeregisterRegister(ServerBootstrap sb, Bootstrap cb, bool sameLoop,
            CancellationToken token)
    {
        IChannel serverChannel = null;
        IChannel clientChannel = null;
        try
        {
            serverChannel = await sb.ChildHandler(new ChannelInboundHandlerAdapter()).BindAsync(token);
            clientChannel = await cb.Handler(new ChannelInboundHandlerAdapter())
                    .ConnectAsync(serverChannel.LocalAddress(), token);

            IEventLoop loop = clientChannel.EventLoop();
            if (!sameLoop)
            {
                for (;;)
                {
                    IEventLoop next = ((IEventLoopGroup)loop.Parent()).Next();
                    if (next != loop)
                    {
                        loop = next;
                        break;
                    }
                }
            }

            await clientChannel.DeregisterAsync(token);
            await loop.RegisterAsync(clientChannel, token);
        }
        finally
        {
            if (clientChannel != null)
            {
                await clientChannel.CloseAsync();
            }

            if (serverChannel != null)
            {
                await serverChannel.CloseAsync();
            }
        }
    }
}
