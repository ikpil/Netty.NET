using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using static Netty.NET.Transport.Tests.SocketMultipleConnectSourceTest;

namespace Netty.NET.Transport.Tests;

// Deterministic CLR timeout/cancellation coverage. These tests hold a native connect boundary;
// they do not count as executions of the original real-network connection-attempt fixture.
public class SocketConnectTimingContractTest
{
    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfiguredTimeoutClosesAnUnfinishedNativeConnect(bool adaptive)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var address = Loopback();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var channel = new PendingSocketConnect(address.AddressFamily);

        try
        {
            var bootstrap = PendingBootstrap(group, channel, adaptive, 2000);
            await Assert.ThrowsAsync<ConnectTimeoutException>(() =>
                bootstrap.ConnectAsync(new IPEndPoint(address, 65535), cancellationToken: cancellation)
                    .WaitAsync(cancellation));
            await channel.CloseFuture().WaitAsync(cancellation);
            Assert.False(channel.IsOpen());
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationClosesAnUnfinishedNativeConnect(bool adaptive)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var address = Loopback();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var channel = new PendingSocketConnect(address.AddressFamily);
        using var connectCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        try
        {
            var connect = PendingBootstrap(group, channel, adaptive, 4000)
                .ConnectAsync(new IPEndPoint(address, 65535), cancellationToken: connectCancellation.Token);
            await channel.Started.Task.WaitAsync(cancellation);
            Assert.False(connect.IsCompleted);
            connectCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(cancellation));
            await channel.CloseFuture().WaitAsync(cancellation);
            Assert.True(connect.IsCanceled);
        }
        finally
        {
            connectCancellation.Cancel();
            await group.StopAsync();
        }
    }

    private static Bootstrap PendingBootstrap(MultiThreadIoEventLoopGroup group, PendingSocketConnect channel,
        bool adaptive, int timeout)
    {
        return new Bootstrap().Group(group).ChannelFactory(() => channel)
        .Handler(new ChannelInboundHandlerAdapter()).Option(ChannelOption.ALLOCATOR, SelectAllocator(adaptive))
        .Option(ChannelOption.CONNECT_TIMEOUT_MILLIS, timeout);
    }

    private sealed class PendingSocketConnect(AddressFamily family) : NioSocketChannel(family)
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override bool DoConnect(EndPoint remoteAddress, EndPoint localAddress)
        {
            // Leave the promise pending without requesting connect readiness for an unconnected socket.
            Started.TrySetResult();
            return false;
        }
    }
}
