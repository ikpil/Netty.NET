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

using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1069 // The xUnit Timeout bounds the Runner body, which has no other cancellable wait.
#pragma warning disable xUnit1051 // The source's bind/register/connect/close calls do not observe the test cancellation.
public class SocketAddressesSourceTest : AbstractSocketTest
{
    protected virtual bool Domain => false;

    [Fact(Timeout = 30000)]
    public async Task TestAddresses()
    {
        await Run(TestContext.Current, (serverBootstrap, bootstrap) => TestAddresses0(serverBootstrap, bootstrap, true));
    }

    [Fact(Timeout = 30000)]
    public async Task TestAddressesConnectWithoutLocalAddress()
    {
        await Run(TestContext.Current, (serverBootstrap, bootstrap) => TestAddresses0(serverBootstrap, bootstrap, false));
    }

    protected virtual void AssertAddress(EndPoint address)
    {
        if (Domain)
        {
            Assert.NotNull(((UnixDomainSocketEndPoint) address).ToString());
            return;
        }

        // EpollSocketAddressesTest's body. InetAddress.isAnyLocalAddress() checks "if the InetAddress is a wildcard
        // address".
        Assert.True(((IPEndPoint) address).Port > 0);
        Assert.False(((IPEndPoint) address).Address.Equals(IPAddress.Any)
                || ((IPEndPoint) address).Address.Equals(IPAddress.IPv6Any));
    }

    private async Task TestAddresses0(ServerBootstrap sb, Bootstrap cb, bool withLocalAddress)
    {
        IChannel serverChannel = null;
        IChannel clientChannel = null;

        try
        {
            TaskCompletionSource<EndPoint> localAddressPromise =
                    new TaskCompletionSource<EndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<EndPoint> remoteAddressPromise =
                    new TaskCompletionSource<EndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            serverChannel = await sb.ChildHandler(new AddressesHandler(localAddressPromise, remoteAddressPromise))
                    .BindAsync();

            clientChannel = await cb.Handler(new ChannelInboundHandlerAdapter()).RegisterAsync();

            Assert.Null(clientChannel.LocalAddress());
            Assert.Null(clientChannel.RemoteAddress());

            if (withLocalAddress)
            {
                await clientChannel.ConnectAsync(serverChannel.LocalAddress(), NewSocketAddress());
            }
            else
            {
                await clientChannel.ConnectAsync(serverChannel.LocalAddress());
            }

            AssertAddress(clientChannel.LocalAddress());
            AssertAddress(clientChannel.RemoteAddress());

            AssertAddress(await localAddressPromise.Task);
            AssertAddress(await remoteAddressPromise.Task);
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

    private sealed class AddressesHandler(
            TaskCompletionSource<EndPoint> localAddressPromise, TaskCompletionSource<EndPoint> remoteAddressPromise)
            : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            localAddressPromise.SetResult(ctx.Channel().LocalAddress());
            remoteAddressPromise.SetResult(ctx.Channel().RemoteAddress());
        }
    }

    protected override List<TestsuitePermutation.IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        if (!Domain)
        {
            return SocketTestPermutation.INSTANCE.SocketWithFastOpen();
        }

        DomainSocketSourceTest.RequireDomainSockets();

        return DomainSocketTestPermutation.INSTANCE.DomainSocket();
    }

    protected override EndPoint NewSocketAddress()
    {
        return Domain ? DomainSocketTestPermutation.NewDomainSocketAddress() : base.NewSocketAddress();
    }
}
#pragma warning restore xUnit1051
#pragma warning restore xUnit1069
