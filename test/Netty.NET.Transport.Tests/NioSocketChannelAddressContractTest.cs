using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

// NioSocketChannel.remoteAddress0() and localAddress0() return javaChannel().socket().getRemoteSocketAddress() and
// getLocalSocketAddress(), which are the SocketChannelImpl.remoteAddress and localAddress fields. The JDK records the
// remote address when the channel is accepted and when it begins to connect (after checkRemote replaced a wildcard
// address with loopback), and the local address when the channel is accepted, bound or its connect completes.
// Socket.RemoteEndPoint and LocalEndPoint throw once the socket is closed, so these cases read the channel under test
// only after close, before any earlier read could fill AbstractChannel's cache.
#pragma warning disable xUnit1051 // Independently owned channel and group teardown.
public class NioSocketChannelAddressContractTest
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("3030:3030:3030:3030:3030:3030:3030:3031", 0L, false)]
    [InlineData("fe80:3030:3030:3030:3030:3030:3030:3031", 0L, true)]
    [InlineData("fe80:3030:3030:3030:3030:3030:3030:3031", 17L, true)]
    public void NormalizePreservesIpv6EndpointScopeAndPort(string address, long scopeId, bool linkLocal)
    {
        const int port = 80;
        IPAddress ip = IPAddress.Parse(address);
        byte[] addressBytes = ip.GetAddressBytes();
        ip.ScopeId = scopeId;
        var endpoint = new IPEndPoint(ip, port);

        var normalized = Assert.IsType<IPEndPoint>(AbstractNioChannel.Normalize(endpoint));
        Assert.Equal(port, normalized.Port);
        Assert.Equal(AddressFamily.InterNetworkV6, normalized.AddressFamily);
        Assert.Equal(linkLocal, normalized.Address.IsIPv6LinkLocal);
        Assert.Equal(scopeId, normalized.Address.ScopeId);
        Assert.Equal(addressBytes, normalized.Address.GetAddressBytes());
    }

    [Fact]
    public async Task ConnectedChannelKeepsRemoteAddressAfterClose()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IChannel server = null, client = null;

        try
        {
            server = await NewServer(group, IPAddress.Loopback, null);
            client = await NewClient(group).ConnectAsync(server.LocalAddress()).WaitAsync(Timeout);
            await client.CloseAsync().WaitAsync(Timeout);
            Assert.False(client.IsOpen());
            Assert.Equal(server.LocalAddress(), client.RemoteAddress());
        }
        finally
        {
            await CloseAll(group, client, server);
        }
    }

    [Fact]
    public async Task AcceptedChannelKeepsRemoteAddressAfterClose()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        IChannel server = null, client = null;

        try
        {
            server = await NewServer(group, IPAddress.Loopback, accepted);
            client = await NewClient(group).ConnectAsync(server.LocalAddress()).WaitAsync(Timeout);
            // The client closes when it reads the child's close, so its address is read first.
            EndPoint clientAddress = client.LocalAddress();
            Assert.NotNull(clientAddress);
            IChannel child = await accepted.Task.WaitAsync(Timeout);
            await child.CloseAsync().WaitAsync(Timeout);
            Assert.False(child.IsOpen());
            Assert.Equal(clientAddress, child.RemoteAddress());
        }
        finally
        {
            await CloseAll(group, client, server);
        }
    }

    [Fact]
    public async Task FailedConnectKeepsTargetRemoteAddress()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var channel = new NioSocketChannel();
        IPEndPoint endpoint = UnusedLoopbackEndPoint();

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => new Bootstrap().Group(group).ChannelFactory(() => channel)
                .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(endpoint).WaitAsync(Timeout));
            Assert.False(channel.IsOpen());
            Assert.Equal(endpoint, channel.RemoteAddress());
        }
        finally
        {
            await group.StopAsync().WaitAsync(Timeout);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WildcardConnectTargetsLoopback(bool ipv6)
    {
        Assert.SkipWhen(ipv6 && !Socket.OSSupportsIPv6, "IPv6 is not supported on this host.");
        IPAddress loopback = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        IPAddress wildcard = ipv6 ? IPAddress.IPv6Any : IPAddress.Any;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IChannel server = null, client = null;

        try
        {
            server = await NewServer(group, loopback, null);
            int port = ((IPEndPoint)server.LocalAddress()).Port;
            client = await NewClient(group).ConnectAsync(new IPEndPoint(wildcard, port)).WaitAsync(Timeout);
            Assert.True(client.IsActive());
            Assert.Equal(new IPEndPoint(loopback, port), client.RemoteAddress());
        }
        finally
        {
            await CloseAll(group, client, server);
        }
    }

    [Fact]
    public async Task ConnectedChannelKeepsLocalAddressAfterClose()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        IChannel server = null, client = null;

        try
        {
            server = await NewServer(group, IPAddress.Loopback, accepted);
            client = await NewClient(group).ConnectAsync(server.LocalAddress()).WaitAsync(Timeout);
            IChannel child = await accepted.Task.WaitAsync(Timeout);
            EndPoint clientAddress = child.RemoteAddress();
            Assert.NotNull(clientAddress);
            await client.CloseAsync().WaitAsync(Timeout);
            Assert.False(client.IsOpen());
            Assert.Equal(clientAddress, client.LocalAddress());
        }
        finally
        {
            await CloseAll(group, client, server);
        }
    }

    [Fact]
    public async Task AcceptedChannelKeepsLocalAddressAfterClose()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        IChannel server = null, client = null;

        try
        {
            server = await NewServer(group, IPAddress.Loopback, accepted);
            client = await NewClient(group).ConnectAsync(server.LocalAddress()).WaitAsync(Timeout);
            IChannel child = await accepted.Task.WaitAsync(Timeout);
            await child.CloseAsync().WaitAsync(Timeout);
            Assert.False(child.IsOpen());
            Assert.Equal(server.LocalAddress(), child.LocalAddress());
        }
        finally
        {
            await CloseAll(group, client, server);
        }
    }

    [Fact]
    public async Task BoundChannelKeepsLocalAddressAfterClose()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IChannel channel = null;

        try
        {
            channel = await NewClient(group).BindAsync(new IPEndPoint(IPAddress.Loopback, 0)).WaitAsync(Timeout);
            await channel.CloseAsync().WaitAsync(Timeout);
            Assert.False(channel.IsOpen());
            IPEndPoint local = Assert.IsType<IPEndPoint>(channel.LocalAddress());
            Assert.Equal(IPAddress.Loopback, local.Address);
            Assert.NotEqual(0, local.Port);
        }
        finally
        {
            await CloseAll(group, channel, null);
        }
    }

    [Fact]
    public async Task FailedConnectKeepsBoundLocalAddress()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var channel = new NioSocketChannel();
        IPEndPoint endpoint = UnusedLoopbackEndPoint();
        IPEndPoint local = UnusedLoopbackEndPoint();

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => new Bootstrap().Group(group).ChannelFactory(() => channel)
                .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(endpoint, local).WaitAsync(Timeout));
            Assert.False(channel.IsOpen());
            Assert.Equal(local, channel.LocalAddress());
        }
        finally
        {
            await group.StopAsync().WaitAsync(Timeout);
        }
    }

    [Fact]
    public void TestAddressIpv4()
    {
        AssertNativeAddressRoundTrip(IPAddress.Loopback);
    }

    [Fact]
    public void TestAddressIpv6()
    {
        Assert.SkipUnless(Socket.OSSupportsIPv6, "IPv6 is not supported on this host.");
        AssertNativeAddressRoundTrip(IPAddress.IPv6Loopback);
    }

    private static void AssertNativeAddressRoundTrip(IPAddress loopback)
    {
        var original = new IPEndPoint(loopback, 9999);
        EndPoint decoded = original.Create(original.Serialize());
        Assert.Equal(original, AbstractNioChannel.Normalize(decoded));

        using var socket = new Socket(loopback.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(loopback, 0));
        var channel = new NioSocketChannel(socket);

        try
        {
            var bound = Assert.IsType<IPEndPoint>(socket.LocalEndPoint);
            Assert.Equal(loopback, bound.Address);
            Assert.NotEqual(0, bound.Port);
            Assert.Equal(bound, channel.LocalAddress());

            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(bound, LinuxSocketOptions.GetLocalEndpoint(socket));
            }
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public Task TestRemoteAddressIpv4()
    {
        return TestRemoteAddress(IPAddress.Loopback, IPAddress.Loopback);
    }

    [Fact]
    public Task TestRemoteAddressIpv6()
    {
        return TestRemoteAddress(IPAddress.IPv6Loopback, IPAddress.IPv6Loopback);
    }

    [Fact]
    public Task TestRemoteAddressIpv4AndServerAutoDetect()
    {
        return TestRemoteAddress(null, IPAddress.Loopback);
    }

    [Fact]
    public Task TestRemoteAddressIpv6ServerAutoDetect()
    {
        return TestRemoteAddress(null, IPAddress.IPv6Loopback);
    }

    private static async Task TestRemoteAddress(IPAddress serverAddress, IPAddress clientAddress)
    {
        AddressFamily family = clientAddress.AddressFamily;
        Assert.SkipUnless(family == AddressFamily.InterNetworkV6 ? Socket.OSSupportsIPv6 : Socket.OSSupportsIPv4,
            $"The host does not support {family}.");
        var cancellationToken = TestContext.Current.CancellationToken;
        var remoteAddress = new TaskCompletionSource<EndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IChannel server = null;

        try
        {
            using var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp);
            var bootstrap = new ServerBootstrap().Group(group).Channel<NioServerSocketChannel>()
                .ChildHandler(new RemoteAddressHandler(remoteAddress));
            server = serverAddress == null
                ? await bootstrap.BindAsync(0, cancellationToken).WaitAsync(Timeout, cancellationToken)
                : await bootstrap.BindAsync(new IPEndPoint(serverAddress, 0), cancellationToken)
                    .WaitAsync(Timeout, cancellationToken);
            var localAddress = Assert.IsType<IPEndPoint>(server.LocalAddress());
            IPEndPoint connectAddress = serverAddress == null
                ? new IPEndPoint(clientAddress, localAddress.Port)
                : localAddress;

            socket.Bind(new IPEndPoint(clientAddress, 0));
            await socket.ConnectAsync(connectAddress, cancellationToken).AsTask().WaitAsync(Timeout, cancellationToken);
            Assert.Equal(socket.LocalEndPoint, await remoteAddress.Task.WaitAsync(Timeout, cancellationToken));
        }
        finally
        {
            await CloseAll(group, null, server);
        }
    }

    private sealed class RemoteAddressHandler(TaskCompletionSource<EndPoint> remoteAddress)
        : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            remoteAddress.SetResult(ctx.Channel().RemoteAddress());
            _ = ctx.CloseAsync();
        }
    }

    [Fact]
    public void TestIp4()
    {
        const int port = 45678;
        byte[] bytes = { 10, 10, 10, 10 };
        var endpoint = new IPEndPoint(new IPAddress(bytes), port);

        SocketAddress encoded = endpoint.Serialize();
        Assert.Equal(16, encoded.Size);
        var decoded = Assert.IsType<IPEndPoint>(endpoint.Create(encoded));

        Assert.Equal(AddressFamily.InterNetwork, decoded.AddressFamily);
        Assert.Equal(bytes, decoded.Address.GetAddressBytes());
        Assert.Equal(port, decoded.Port);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestIp6(bool linkLocal)
    {
        const int port = 45678;
        const uint scope = 12345;
        const int scopeOffset = 24;
        var bytes = new byte[16];
        Array.Fill(bytes, (byte)1);

        if (linkLocal)
        {
            bytes[0] = 0xfe;
            bytes[1] = 0x80;
        }

        var endpoint = new IPEndPoint(new IPAddress(bytes, scope), port);

        SocketAddress encoded = endpoint.Serialize();
        Assert.Equal(28, encoded.Size);
        Assert.Equal(scope, BitConverter.ToUInt32(encoded.Buffer.Span.Slice(scopeOffset)));
        var decoded = Assert.IsType<IPEndPoint>(endpoint.Create(encoded));

        Assert.Equal(AddressFamily.InterNetworkV6, decoded.AddressFamily);
        Assert.Equal(bytes, decoded.Address.GetAddressBytes());
        // IPEndPoint.Create only retains the scope ID for link-local addresses.
        Assert.Equal(linkLocal ? scope : 0L, decoded.Address.ScopeId);
        Assert.Equal(port, decoded.Port);
    }

    [Fact]
    public void TestWriteIp4ReadIpv6Mapped()
    {
        const int port = 45678;
        byte[] bytes = { 10, 10, 10, 10 };
        var endpoint = new IPEndPoint(new IPAddress(bytes).MapToIPv6(), port);

        SocketAddress encoded = endpoint.Serialize();
        Assert.Equal(28, encoded.Size);
        var mapped = Assert.IsType<IPEndPoint>(endpoint.Create(encoded));
        Assert.True(mapped.Address.IsIPv4MappedToIPv6);

        var decoded = Assert.IsType<IPEndPoint>(AbstractNioChannel.Normalize(mapped));
        Assert.Equal(AddressFamily.InterNetwork, decoded.AddressFamily);
        Assert.Equal(bytes, decoded.Address.GetAddressBytes());
        Assert.Equal(port, decoded.Port);
    }

    private static IPEndPoint UnusedLoopbackEndPoint()
    {
        using var listener = new TcpListener(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Start();
        return (IPEndPoint)listener.LocalEndpoint;
    }

    private static Task<IChannel> NewServer(IEventLoopGroup group, IPAddress address,
                                            TaskCompletionSource<IChannel> accepted)
    {
        return new ServerBootstrap().Group(group).Channel<NioServerSocketChannel>()
            .ChildHandler(new ActionChannelInitializer<IChannel>(ch => accepted?.TrySetResult(ch)))
            .BindAsync(new IPEndPoint(address, 0)).WaitAsync(Timeout);
    }

    private static Bootstrap NewClient(IEventLoopGroup group)
    {
        return new Bootstrap().Group(group).Channel<NioSocketChannel>().Handler(new ChannelInboundHandlerAdapter());
    }

    private static async Task CloseAll(MultiThreadIoEventLoopGroup group, IChannel client, IChannel server)
    {
        if (client != null)
        {
            await client.CloseAsync();
        }

        if (server != null)
        {
            await server.CloseAsync();
        }

        await group.StopAsync().WaitAsync(Timeout);
    }
}
