using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051 // Independent cleanup.
public class DomainSocketContractTest
{
    [Fact(Timeout = 60000)]
    public async Task TestReadLoop()
    {
        DomainSocketSourceTest.RequireDomainSockets();
        const int dataLength = 4;
        UnixDomainSocketEndPoint endpoint = DomainSocketSourceTest.NewAddress();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var recorder = new ReadLoopHandler(dataLength);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = null;
        IChannel server = null;

        try
        {
            server = await new ServerBootstrap().Group(group).Channel<NioServerDomainSocketChannel>()
                .ChildOption(ChannelOption.RECVBUF_ALLOCATOR,
                    new FixedRecvByteBufAllocator(1).MaxMessagesPerRead(dataLength + 1))
                .ChildHandler(recorder)
                .BindAsync(endpoint, cancellationToken);

            client = await new Bootstrap().Group(group).Channel<NioDomainSocketChannel>()
                .Handler(new ChannelInboundHandlerAdapter())
                .ConnectAsync(endpoint, cancellationToken);

            await client.WriteAndFlushAsync(client.Alloc().Buffer(dataLength).WriteZero(dataLength), cancellationToken);
            (int[] sizes, int readCompleteCount) = await recorder.Completion.WaitAsync(cancellationToken);

            Assert.Equal(new[] { 1, 1, 1, 1 }, sizes);
            Assert.Equal(1, readCompleteCount);
        }
        finally
        {
            try
            {
                await Task.WhenAll(
                    client?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    server?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask);
            }
            finally
            {
                await group.StopAsync();
            }
        }
    }

    [Fact(Timeout = 10000)]
    public async Task BootstrapExchangesBytesAfterHalfCloseAndRemovesTheListenerPath()
    {
        DomainSocketSourceTest.RequireDomainSockets();
        var endpoint = DomainSocketSourceTest.NewAddress();
        var group = new MultiThreadIoEventLoopGroup(2, NioIoHandler.NewFactory());
        var child = new ExchangeHandler();
        var clientHandler = new ExchangeHandler();
        var cancellation = TestContext.Current.CancellationToken;

        try
        {
            var server = await new ServerBootstrap().Group(group).Channel<NioServerDomainSocketChannel>()
                .ChildOption(ChannelOption.ALLOW_HALF_CLOSURE, true).ChildHandler(child)
                .BindAsync(endpoint, cancellation);
            Assert.True(File.Exists(endpoint.ToString()));
            var client = (NioDomainSocketChannel)await new Bootstrap().Group(group).Channel<NioDomainSocketChannel>()
                .Handler(clientHandler).ConnectAsync(endpoint, cancellationToken: cancellation);
            var accepted = Assert.IsType<NioDomainSocketChannel>(await child.Active.Task.WaitAsync(cancellation));
            Assert.Same(server, accepted.Parent());
            Assert.Equal(endpoint.ToString(), client.RemoteAddress().ToString());
            Assert.Equal(endpoint.ToString(), accepted.LocalAddress().ToString());
            await client.WriteAndFlushAsync(Unpooled.WrappedBuffer(new byte[] { 42 }), cancellation);
            Assert.Equal(42, await child.ByteRead.Task.WaitAsync(cancellation));
            await client.ShutdownOutputAsync();
            await child.InputClosed.Task.WaitAsync(cancellation);
            Assert.True(accepted.IsActive());
            await accepted.WriteAndFlushAsync(Unpooled.WrappedBuffer(new byte[] { 73 }), cancellation);
            Assert.Equal(73, await clientHandler.ByteRead.Task.WaitAsync(cancellation));
            await group.StopAsync();
            Assert.False(File.Exists(endpoint.ToString()));
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task AFailedBindLeavesTheFirstListenersPathAndConnectionIntact()
    {
        DomainSocketSourceTest.RequireDomainSockets();
        var endpoint = DomainSocketSourceTest.NewAddress();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new ExchangeHandler();
        var cancellation = TestContext.Current.CancellationToken;

        try
        {
            await new ServerBootstrap().Group(group).Channel<NioServerDomainSocketChannel>()
                .ChildHandler(accepted).BindAsync(endpoint, cancellation);
            await Assert.ThrowsAsync<SocketException>(() => new ServerBootstrap().Group(group)
                .Channel<NioServerDomainSocketChannel>().ChildHandler(new ChannelInboundHandlerAdapter())
                .BindAsync(endpoint, cancellation));
            Assert.True(File.Exists(endpoint.ToString()));
            using var peer = DomainSocketSourceTest.NewSocket();
            await peer.ConnectAsync(endpoint, cancellation);
            await accepted.Active.Task.WaitAsync(cancellation);
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact]
    public async Task DomainOptionsDoNotApplyTcpOrIpControlsToTheSocket()
    {
        DomainSocketSourceTest.RequireDomainSockets();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var client = new NioDomainSocketChannel();
        var server = new NioServerDomainSocketChannel();

        try
        {
            await group.RegisterAsync(client);
            await group.RegisterAsync(server);
            Assert.False(client.Config().SetOption(ChannelOption.TCP_NODELAY, true));
            Assert.False(client.Config().TryGetOption(ChannelOption.IP_TOS, out _));
            Assert.False(server.Config().TryGetOption(ChannelOption.ALLOW_HALF_CLOSURE, out _));
            Assert.True(server.Config().TryGetOption(ChannelOption.SO_BACKLOG, out int defaultBacklog));
            Assert.Equal(NetUtil.SOMAXCONN, defaultBacklog);
            Assert.True(server.Config().SetOption(ChannelOption.SO_BACKLOG, 32));
            Assert.True(server.Config().TryGetOption(ChannelOption.SO_BACKLOG, out int backlog));
            Assert.Equal(32, backlog);
            Assert.Contains(ChannelOption.SO_SNDBUF, client.Config().GetOptions().Keys);
        }
        finally
        {
            await group.StopAsync();
        }
    }

    private sealed class ReadLoopHandler(int expectedBytes) : SimpleChannelInboundHandler<ByteBuf>
    {
        private readonly List<int> _sizes = new();
        private readonly TaskCompletionSource<(int[] Sizes, int ReadCompleteCount)> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _bytesRead;
        private int _readCompleteCount;

        internal Task<(int[] Sizes, int ReadCompleteCount)> Completion => _completion.Task;

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf message)
        {
            int size = message.ReadableBytes();
            _sizes.Add(size);
            _bytesRead += size;
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            _readCompleteCount++;

            if (_bytesRead >= expectedBytes)
            {
                _completion.TrySetResult((_sizes.ToArray(), _readCompleteCount));
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _completion.TrySetException(cause);
            _ = ctx.CloseAsync();
        }
    }

    private sealed class ExchangeHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        internal readonly TaskCompletionSource<IChannel> Active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<int> ByteRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource InputClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Active.TrySetResult(ctx.Channel());
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            ByteRead.TrySetResult(msg.ReadByte());
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is ChannelInputShutdownEvent)
            {
                InputClosed.TrySetResult();
            }
        }
    }
}
