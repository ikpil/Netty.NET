/*
 * Copyright 2025 The Netty Project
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

public class IoUringAutoReadTest
{
    [Fact(Timeout = 60000)]
    public async Task TestLateAutoRead()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            IChannel server = await new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()
                    .ChildHandler(new LateAutoReadHandler()).BindAsync(0, token);

            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(server.LocalAddress(), token);
            using var stream = new NetworkStream(socket);
            var bytes = new byte[1];

            await stream.WriteAsync(new byte[] { 1 }, token);
            await stream.FlushAsync(token);
            await stream.ReadExactlyAsync(bytes, token);
            Assert.Equal(1, bytes[0]);

            await stream.WriteAsync(new byte[] { 2 }, token);
            await stream.FlushAsync(token);
            await stream.ReadExactlyAsync(bytes, token);
            Assert.Equal(2, bytes[0]);
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }

    private sealed class LateAutoReadHandler : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ctx.Channel().Config().SetAutoRead(false);
            _ = ctx.WriteAndFlushAsync(msg);
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            ctx.Read();
        }
    }
}
