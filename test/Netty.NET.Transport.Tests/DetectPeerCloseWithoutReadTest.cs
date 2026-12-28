/*
 * Copyright 2017 The Netty Project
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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Transport.Tests;

#pragma warning disable CS0612 // The upstream test sets both receive limits explicitly.
public abstract class DetectPeerCloseWithoutReadTest
{
    protected abstract IEventLoopGroup NewGroup();

    protected abstract Type ServerChannel();

    protected abstract Type ClientChannel();

    [Fact(Timeout = 10000)]
    public Task ClientCloseWithoutServerReadIsDetectedNoExtraReadRequested()
    {
        return ClientCloseWithoutServerReadIsDetected0(false, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 10000)]
    public Task ClientCloseWithoutServerReadIsDetectedExtraReadRequested()
    {
        return ClientCloseWithoutServerReadIsDetected0(true, TestContext.Current.CancellationToken);
    }

    private async Task ClientCloseWithoutServerReadIsDetected0(bool extraReadRequested, CancellationToken cancellationToken)
    {
        IEventLoopGroup serverGroup = null;
        IEventLoopGroup clientGroup = null;
        IChannel serverChannel = null;
        try
        {
            const int expectedBytes = 100;
            var handler = new TestHandler(extraReadRequested);
            serverGroup = NewGroup();
            clientGroup = NewGroup();
            var sb = new ServerBootstrap();
            sb.Group(serverGroup);
            sb.Channel(ServerChannel());
            sb.ChildOption(ChannelOption.AUTO_READ, false);
            sb.ChildOption(ChannelOption.MAX_MESSAGES_PER_READ, 1);
            sb.ChildOption(ChannelOption.RCVBUF_ALLOCATOR, new FixedRecvByteBufAllocator(expectedBytes / 10));
            sb.ChildHandler(new ActionChannelInitializer<IChannel>(ch => ch.Pipeline().AddLast(handler)));
            serverChannel = await sb.BindAsync(new IPEndPoint(IPAddress.Any, 0));

            var cb = new Bootstrap();
            cb.Group(serverGroup);
            cb.Channel(ClientChannel());
            cb.Handler(new ChannelInboundHandlerAdapter());
            IChannel clientChannel = await cb.ConnectAsync(serverChannel.LocalAddress());
            ByteBuf buf = clientChannel.Alloc().Buffer(expectedBytes);
            buf.WriterIndex(buf.WriterIndex() + expectedBytes);
            _ = clientChannel.WriteAndFlushAsync(buf).ContinueWith(_ => clientChannel.CloseAsync(),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();

            await handler.Latch.Task.WaitAsync(cancellationToken);
            Assert.Equal(expectedBytes, handler.BytesRead);
        }
        finally
        {
            if (serverChannel != null)
            {
                await serverChannel.CloseAsync();
            }

            _ = serverGroup?.ShutdownGracefullyAsync();
            _ = clientGroup?.ShutdownGracefullyAsync();
        }
    }

    [Fact(Timeout = 10000)]
    public Task ServerCloseWithoutClientReadIsDetectedNoExtraReadRequested()
    {
        return ServerCloseWithoutClientReadIsDetected0(false, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 10000)]
    public Task ServerCloseWithoutClientReadIsDetectedExtraReadRequested()
    {
        return ServerCloseWithoutClientReadIsDetected0(true, TestContext.Current.CancellationToken);
    }

    private async Task ServerCloseWithoutClientReadIsDetected0(bool extraReadRequested, CancellationToken cancellationToken)
    {
        IEventLoopGroup serverGroup = null;
        IEventLoopGroup clientGroup = null;
        IChannel serverChannel = null;
        IChannel clientChannel = null;
        try
        {
            const int expectedBytes = 100;
            var handler = new TestHandler(extraReadRequested);
            serverGroup = NewGroup();
            clientGroup = NewGroup();
            var sb = new ServerBootstrap();
            sb.Group(serverGroup);
            sb.Channel(ServerChannel());
            sb.ChildHandler(new ActionChannelInitializer<IChannel>(ch =>
                ch.Pipeline().AddLast(new WriteOnActiveHandler(expectedBytes))));
            serverChannel = await sb.BindAsync(new IPEndPoint(IPAddress.Any, 0));

            var cb = new Bootstrap();
            cb.Group(serverGroup);
            cb.Channel(ClientChannel());
            cb.Option(ChannelOption.AUTO_READ, false);
            cb.Option(ChannelOption.MAX_MESSAGES_PER_READ, 1);
            cb.Option(ChannelOption.RCVBUF_ALLOCATOR, new FixedRecvByteBufAllocator(expectedBytes / 10));
            cb.Handler(new ActionChannelInitializer<IChannel>(ch => ch.Pipeline().AddLast(handler)));
            clientChannel = await cb.ConnectAsync(serverChannel.LocalAddress());

            await handler.Latch.Task.WaitAsync(cancellationToken);
            Assert.Equal(expectedBytes, handler.BytesRead);
        }
        finally
        {
            if (serverChannel != null)
            {
                await serverChannel.CloseAsync();
            }

            if (clientChannel != null)
            {
                await clientChannel.CloseAsync();
            }

            _ = serverGroup?.ShutdownGracefullyAsync();
            _ = clientGroup?.ShutdownGracefullyAsync();
        }
    }

    private sealed class WriteOnActiveHandler(int expectedBytes) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            ByteBuf buf = ctx.Alloc().Buffer(expectedBytes);
            buf.WriterIndex(buf.WriterIndex() + expectedBytes);
            _ = ctx.WriteAndFlushAsync(buf).ContinueWith(_ => ctx.CloseAsync(),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
            ctx.FireChannelActive();
        }
    }

    private sealed class TestHandler(bool extraReadRequested) : SimpleChannelInboundHandler<ByteBuf>
    {
        internal readonly TaskCompletionSource Latch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int BytesRead;

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            Interlocked.Add(ref BytesRead, msg.ReadableBytes());
            if (extraReadRequested)
            {
                ctx.Read();
            }
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            Latch.TrySetResult();
            ctx.FireChannelInactive();
        }
    }
}
#pragma warning restore CS0612
