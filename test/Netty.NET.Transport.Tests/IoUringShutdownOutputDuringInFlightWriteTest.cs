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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.IoUringRefCntZeroAwaiter;

namespace Netty.NET.Transport.Tests;

public class IoUringShutdownOutputDuringInFlightWriteTest
{
    private enum WriteMode
    {
        PLAIN,
        ZERO_COPY
    }

    // With AUTO_READ disabled on the peer, keep a large write outstanding during shutdown.
    private const int WRITE_SIZE = 1024 * 1024;

    [Fact(Timeout = 60000)]
    public async Task TestCloseCompletesAfterShutdownOutputDuringInFlightWrite()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        await RunTest(WriteMode.PLAIN, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 60000)]
    public async Task TestCloseCompletesAfterShutdownOutputDuringInFlightZeroCopyWrite()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsSendZcSupported(), "SEND_ZC unavailable.");
        await RunTest(WriteMode.ZERO_COPY, TestContext.Current.CancellationToken);
    }

    private static async Task RunTest(WriteMode writeMode, CancellationToken cancellationToken)
    {
        var serverGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        var clientGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        IChannel serverChannel = null;
        IChannel clientChannel = null;
        var handler = new WriteHandler();
        var timeout = TimeSpan.FromSeconds(5);

        try
        {
            var sb = new ServerBootstrap();
            sb.Group(serverGroup)
                    .Channel<IoUringServerSocketChannel>()
                    .ChildOption(ChannelOption.AUTO_READ, false)
                    .ChildHandler(new ChannelInboundHandlerAdapter());
            serverChannel = await sb.BindAsync(0, cancellationToken);

            var cb = new Bootstrap();
            cb.Group(clientGroup)
                    .Channel<IoUringSocketChannel>();
            if (writeMode == WriteMode.ZERO_COPY)
            {
                cb.Option(IoUringChannelOption.IO_URING_WRITE_ZERO_COPY_THRESHOLD, 1024);
            }

            cb.Handler(handler);
            clientChannel = await cb.ConnectAsync(serverChannel.LocalAddress(), cancellationToken);

            await handler.OutputShutdown.Task.WaitAsync(timeout, cancellationToken);
            ByteBuf buffer = handler.Buffer;
            Assert.NotNull(buffer);
            Assert.Equal(1, handler.RefCntAfterShutdown);

            Assert.True(await AwaitRefCntZero(clientChannel, buffer, timeout),
                    "write buffer was not released after its terminal completion");

            await clientChannel.CloseAsync().WaitAsync(timeout, cancellationToken);
            Assert.False(clientChannel.IsActive());
            Assert.False(clientChannel.IsOpen());

            Task writeFuture = handler.WriteFuture;
            Assert.NotNull(writeFuture);
            await Assert.ThrowsAnyAsync<ChannelOutputShutdownException>(() => writeFuture.WaitAsync(timeout, cancellationToken));
        }
        finally
        {
            if (clientChannel != null)
            {
                await Task.WhenAny(clientChannel.CloseAsync(), Task.Delay(timeout));
            }

            if (serverChannel != null)
            {
                await Task.WhenAny(serverChannel.CloseAsync(), Task.Delay(timeout));
            }

            await Task.WhenAny(serverGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(2)),
                    Task.Delay(timeout));
            await Task.WhenAny(clientGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(2)),
                    Task.Delay(timeout));
        }
    }

    private sealed class WriteHandler : ChannelInboundHandlerAdapter
    {
        internal readonly TaskCompletionSource OutputShutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ByteBuf Buffer;
        internal Task WriteFuture;
        internal int RefCntAfterShutdown = -1;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Buffer = ctx.Alloc().DirectBuffer(WRITE_SIZE);
            Buffer.WriteZero(WRITE_SIZE);

            // Submit and shut down in the same loop task, before the loop can process the write CQE.
            WriteFuture = ctx.WriteAndFlushAsync(Buffer);
            _ = ((IDuplexChannel)ctx.Channel()).ShutdownOutputAsync();
            RefCntAfterShutdown = Buffer.RefCnt();
            OutputShutdown.TrySetResult();
        }
    }
}
