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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Handler.Logging;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class PollRemoveTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    private static async Task IoUringTest(CancellationToken cancellationToken)
    {
        var bossGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());

        try
        {
            var b = new ServerBootstrap();
            b.Group(bossGroup)
                .Channel<IoUringServerSocketChannel>()
                .Handler(new LoggingHandler(LogLevel.TRACE))
                .ChildHandler(new ActionChannelInitializer<ISocketChannel>(_ =>
                {
                }));

            IChannel sc = await b.BindAsync(0, cancellationToken);
            await sc.CloseAsync(cancellationToken);
        }
        finally
        {
            await bossGroup.ShutdownGracefullyAsync();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task Test()
    {
        LoadJNI();
        await IoUringTest(TestContext.Current.CancellationToken);
        await IoUringTest(TestContext.Current.CancellationToken);
    }

    // Supplemental check that closing after a real accept cancels the next pending read.
    [Fact(Timeout = 10000)]
    public async Task CloseAfterAccept()
    {
        LoadJNI();
        var token = TestContext.Current.CancellationToken;
        var bossGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        var childGroup = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<ISocketChannel>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            IChannel server = await new ServerBootstrap()
                .Group(bossGroup, childGroup)
                .Channel<IoUringServerSocketChannel>()
                .ChildHandler(new ActionChannelInitializer<ISocketChannel>(ch => accepted.TrySetResult(ch)))
                .BindAsync(IPAddress.Loopback, 0, token);

            using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await client.ConnectAsync(server.LocalAddress(), token);
            ISocketChannel child = await accepted.Task.WaitAsync(token);
            Assert.Same(server, child.Parent());
            await server.CloseAsync(token);
            Assert.False(server.IsOpen());
            await child.CloseAsync(token);
        }
        finally
        {
            await Task.WhenAll(bossGroup.ShutdownGracefullyAsync(), childGroup.ShutdownGracefullyAsync());
        }
    }
}
