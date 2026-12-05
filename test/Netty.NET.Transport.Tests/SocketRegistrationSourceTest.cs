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

using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Transport.Tests;

public class SocketRegistrationSourceTest : AbstractSocketTest
{
    [Fact(Timeout = 30_000)]
    public Task TestDeregisterRegisterSameEventLoop()
    {
        return Run(TestContext.Current, (server, client) => TestDeregisterRegister(server, client, sameLoop: true));
    }

    [Fact(Timeout = 30_000)]
    public Task TestDeregisterRegisterDifferentEventLoop()
    {
        return Run(TestContext.Current, (server, client) => TestDeregisterRegister(server, client, sameLoop: false));
    }

    private static async Task TestDeregisterRegister(ServerBootstrap sb, Bootstrap cb, bool sameLoop)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel serverChannel = null;
        IChannel clientChannel = null;

        try
        {
            serverChannel = await sb.ChildHandler(new ChannelInboundHandlerAdapter()).BindAsync(cancellationToken);
            clientChannel = await cb.Handler(new ChannelInboundHandlerAdapter())
                .ConnectAsync(serverChannel.LocalAddress(), cancellationToken);
            IEventLoop loop = clientChannel.EventLoop();

            if (!sameLoop)
            {
                var parent = (IEventLoopGroup)loop.Parent();

                for (;;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IEventLoop next = parent.Next();
                    if (!ReferenceEquals(next, loop))
                    {
                        loop = next;
                        break;
                    }
                }
            }

            await clientChannel.DeregisterAsync(cancellationToken);
            await loop.RegisterAsync(clientChannel, cancellationToken);
        }
        finally
        {
            if (clientChannel != null)
            {
                await clientChannel.CloseAsync(CancellationToken.None);
            }

            if (serverChannel != null)
            {
                await serverChannel.CloseAsync(CancellationToken.None);
            }
        }
    }
}
