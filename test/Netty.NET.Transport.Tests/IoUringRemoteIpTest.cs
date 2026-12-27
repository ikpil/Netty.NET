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

using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringRemoteIpTest
{
    [Fact]
    public async Task TestRemoteAddressIpv4()
    {
        await TestRemoteAddress(IPAddress.Loopback, IPAddress.Loopback);
    }

    [Fact]
    public async Task TestRemoteAddressIpv6()
    {
        await TestRemoteAddress(IPAddress.IPv6Loopback, IPAddress.IPv6Loopback);
    }

    [Fact]
    public async Task TestRemoteAddressIpv4AndServerAutoDetect()
    {
        await TestRemoteAddress(null, IPAddress.Loopback);
    }

    [Fact]
    public async Task TestRemoteAddressIpv6ServerAutoDetect()
    {
        await TestRemoteAddress(null, IPAddress.IPv6Loopback);
    }

    private static async Task TestRemoteAddress(IPAddress server, IPAddress client)
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        var promise = new TaskCompletionSource<EndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bossGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        var token = TestContext.Current.CancellationToken;
        using var socket = new Socket(client.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            var b = new ServerBootstrap();
            b.Group(bossGroup).Channel<IoUringServerSocketChannel>().ChildHandler(new RemoteAddressHandler(promise));

            IChannel channel;
            EndPoint connectAddress;
            if (server == null)
            {
                channel = await b.BindAsync(0, token);
                connectAddress = new IPEndPoint(client, ((IPEndPoint)channel.LocalAddress()).Port);
            }
            else
            {
                try
                {
                    channel = await b.BindAsync(server, 0, token);
                }
                catch (SocketException error)
                {
                    Assert.Skip("Bind failed, address family not supported? " + error.Message);
                    throw;
                }

                connectAddress = channel.LocalAddress();
            }

            try
            {
                socket.Bind(new IPEndPoint(client, 0));
            }
            catch (SocketException error)
            {
                Assert.Skip("Bind failed, address family not supported? " + error.Message);
            }

            await socket.ConnectAsync(connectAddress, token);
            Assert.Equal(socket.LocalEndPoint, await promise.Task.WaitAsync(token));
            await channel.CloseAsync();
        }
        finally
        {
            await bossGroup.ShutdownGracefullyAsync();
        }
    }

    private sealed class RemoteAddressHandler(TaskCompletionSource<EndPoint> promise) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            promise.SetResult(ctx.Channel().RemoteAddress());
            _ = ctx.CloseAsync();
        }
    }
}
