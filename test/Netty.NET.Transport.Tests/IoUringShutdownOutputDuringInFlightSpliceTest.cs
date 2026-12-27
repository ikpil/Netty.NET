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
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.IoUringRefCntZeroAwaiter;

namespace Netty.NET.Transport.Tests;

public class IoUringShutdownOutputDuringInFlightSpliceTest
{
    private static readonly byte[] PAYLOAD = "hello splice race"u8.ToArray();

    [Fact(Timeout = 60000)]
    public async Task TestCloseCompletesAfterShutdownOutputDuringInFlightSplice()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsSpliceSupported(), "SPLICE unavailable.");
        var cancellationToken = TestContext.Current.CancellationToken;
        string file = Path.GetTempFileName();
        File.WriteAllBytes(file, PAYLOAD);
        var serverGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        var clientGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        IChannel serverChannel = null;
        IChannel clientChannel = null;
        var handler = new WriteHandler(file);
        var timeout = TimeSpan.FromSeconds(5);

        try
        {
            var sb = new ServerBootstrap();
            sb.Group(serverGroup)
                    .Channel<IoUringServerSocketChannel>()
                    .ChildOption(ChannelOption.AUTO_READ, true)
                    .ChildHandler(new ChannelInboundHandlerAdapter());
            serverChannel = await sb.BindAsync(0, cancellationToken);

            var cb = new Bootstrap();
            cb.Group(clientGroup)
                    .Channel<IoUringSocketChannel>();
            cb.Handler(handler);
            clientChannel = await cb.ConnectAsync(serverChannel.LocalAddress(), cancellationToken);

            await handler.OutputShutdown.Task.WaitAsync(timeout, cancellationToken);
            DefaultFileRegion region = handler.Region;
            Assert.NotNull(region);
            Assert.Equal(1, handler.RefCntAfterShutdown);
            Assert.True(handler.OpenAfterShutdown);

            Assert.True(await AwaitRefCntZero(clientChannel, region, timeout),
                    "file region was not released after its terminal completion");

            await clientChannel.CloseAsync(cancellationToken).WaitAsync(timeout, cancellationToken);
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
                await Task.WhenAny(clientChannel.CloseAsync(CancellationToken.None), Task.Delay(timeout, CancellationToken.None));
            }

            if (serverChannel != null)
            {
                await Task.WhenAny(serverChannel.CloseAsync(CancellationToken.None), Task.Delay(timeout, CancellationToken.None));
            }

            await Task.WhenAny(serverGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(2)),
                    Task.Delay(timeout, CancellationToken.None));
            await Task.WhenAny(clientGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(2)),
                    Task.Delay(timeout, CancellationToken.None));
            File.Delete(file);
        }
    }

    private sealed class WriteHandler(string file) : ChannelInboundHandlerAdapter
    {
        internal readonly TaskCompletionSource OutputShutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DefaultFileRegion Region;
        internal Task WriteFuture;
        internal int RefCntAfterShutdown = -1;
        internal bool OpenAfterShutdown;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Region = new DefaultFileRegion(File.OpenRead(file), 0, PAYLOAD.Length);

            // Shut down in the same task, before the kernel has picked up the file and pipe descriptors.
            WriteFuture = ctx.WriteAndFlushAsync(Region);
            _ = ((IDuplexChannel)ctx.Channel()).ShutdownOutputAsync();
            RefCntAfterShutdown = Region.RefCnt();
            OpenAfterShutdown = Region.IsOpen();
            OutputShutdown.TrySetResult();
        }
    }
}
