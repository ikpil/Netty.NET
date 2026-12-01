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
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class NioSocketChannelTest
{
    [Theory(Timeout = 30_000)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    public async Task TestFlushDoesNotScheduleTaskAfterDrainingOutboundBuffer(int bufferCount, int writeSpinCount)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var channel = new NioSocketChannel(AddressFamily.InterNetwork);
        using var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        try
        {
            server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            server.Listen(1);
            channel.Config().SetWriteSpinCount(writeSpinCount);
            await new Bootstrap().Group(group).ChannelFactory(() => channel)
                .Handler(new ChannelInboundHandlerAdapter())
                .ConnectAsync(server.LocalEndPoint, cancellationToken);
            using Socket peer = await server.AcceptAsync(cancellationToken);

            var loop = (SingleThreadEventLoop)channel.EventLoop();
            await loop.SubmitAsync(() =>
            {
                var writes = new Task[bufferCount];
                for (int i = 0; i < bufferCount; i++)
                {
                    writes[i] = channel.WriteAsync(Unpooled.DirectBuffer(1).WriteByte(i), cancellationToken);
                }

                // Observe pending tasks before the event loop can run any additional work.
                int pendingTasks = loop.PendingTasks();
                channel.Flush();

                Assert.All(writes, write => Assert.True(write.IsCompletedSuccessfully));
                Assert.True(channel.OutboundBuffer().IsEmpty());
                Assert.Equal(pendingTasks, loop.PendingTasks());
            }, cancellationToken);

            using var stream = new NetworkStream(peer);
            byte[] received = new byte[bufferCount];
            await stream.ReadExactlyAsync(received, cancellationToken);

            for (int i = 0; i < received.Length; i++)
            {
                Assert.Equal((byte)i, received[i]);
            }
        }
        finally
        {
            try
            {
                if (channel.IsRegistered())
                {
                    await channel.CloseAsync(CancellationToken.None);
                }
                else
                {
                    channel.CloseForcibly();
                }
            }
            finally
            {
                await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
            }
        }
    }
}
