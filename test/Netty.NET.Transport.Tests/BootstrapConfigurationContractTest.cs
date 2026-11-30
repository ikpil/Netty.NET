using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Resolver;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051 // Independent group cleanup.
public class BootstrapConfigurationContractTest
{
    [Fact]
    public async Task FactoryFailureFaultsTheReturnedTaskWithoutFabricatingAChannel()
    {
        var exception = new InvalidOperationException("newChannel crash");
        var group = new DefaultEventLoopGroup(1);

        try
        {
            var bootstrap = new Bootstrap().Group(group).Handler(new ChannelInboundHandlerAdapter()).ChannelFactory(() => throw exception);
            Task<IChannel> future = null;
            Assert.Null(Record.Exception(() =>
            {
                future = bootstrap.ConnectAsync(LocalAddress.ANY);
            }));
            Assert.NotNull(future);
            // Should fail with the RuntimeException.
            Assert.Same(exception, await Assert.ThrowsAsync<InvalidOperationException>(() => future.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.True(future.IsFaulted);
            Assert.True(future.IsCompleted);
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact]
    public async Task ClientConfigIsLiveButMapsAndClonesAreIndependentReadOnlySnapshots()
    {
        var group = new DefaultEventLoopGroup(1);
        var owner = group.Next();
        var key = AttributeKey<string>.ValueOf(Guid.NewGuid().ToString());
        var handler = new ChannelInboundHandlerAdapter();
        Func<IChannel> factory = () => new LocalChannel();
        var local = new LocalAddress("config-local");
        var remote = new LocalAddress("config-remote");
        var bootstrap = new Bootstrap().Group(group).ChannelFactory(factory).Handler(handler).LocalAddress(local).RemoteAddress(remote)
            .Option(ChannelOption.AUTO_READ, true).Option(ChannelOption.CONNECT_TIMEOUT_MILLIS, 100).Attr(key, "old");

        try
        {
            var config = bootstrap.Config();
            Assert.Same(config, bootstrap.Config());
            Assert.Same(group, config.Group());
            Assert.Same(factory, config.ChannelFactory());
            Assert.Same(handler, config.Handler());
            Assert.Same(local, config.LocalAddress());
            Assert.Same(remote, config.RemoteAddress());
            var options = config.Options();
            var attributes = config.Attrs();
            Assert.Throws<NotSupportedException>(() => ((IDictionary<ChannelOption, object>)options)[ChannelOption.AUTO_READ] = false);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<IAttributeKey, object>)attributes)[key] = "overwrite");
            var clone = bootstrap.Clone(owner);
            bootstrap.Option(ChannelOption.AUTO_READ, false).Attr(key, "new");
            Assert.Equal(true, options[ChannelOption.AUTO_READ]);
            Assert.Equal("old", attributes[key]);
            Assert.Equal(false, config.Options()[ChannelOption.AUTO_READ]);
            Assert.Equal("new", config.Attrs()[key]);
            Assert.Equal(true, clone.Config().Options()[ChannelOption.AUTO_READ]);
            Assert.Equal("old", clone.Config().Attrs()[key]);
            Assert.Same(owner, clone.Config().RegistrationEventLoop);
            Assert.Equal(new ChannelOption[] { ChannelOption.AUTO_READ, ChannelOption.CONNECT_TIMEOUT_MILLIS }, options.Keys);
            Assert.Contains("resolver:", config.ToString());
            Assert.Contains("localAddress:", config.ToString());
            Assert.Contains("remoteAddress:", config.ToString());
            Assert.Contains("options:", config.ToString());
            Assert.Contains("attrs:", config.ToString());
            bootstrap.DisableResolver();
            Assert.Null(config.Resolver());
            Assert.DoesNotContain("resolver:", config.ToString());
            bootstrap.Resolver<IPEndPoint>(null);
            Assert.Same(DefaultAddressResolverGroup.INSTANCE, config.Resolver());
            Assert.Contains("resolver:", config.ToString());
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact]
    public async Task ServerConfigSeparatesParentChildAndCloneStateWithoutExposingMutableMaps()
    {
        var parent = new DefaultEventLoopGroup(1);
        var child = new DefaultEventLoopGroup(1);
        var key = AttributeKey<string>.ValueOf(Guid.NewGuid().ToString());
        var handler = new ChannelInboundHandlerAdapter();
        var childHandler = new ChannelInboundHandlerAdapter();
        var bootstrap = new ServerBootstrap().Group(parent, child).Channel<LocalServerChannel>().Handler(handler).ChildHandler(childHandler)
            .Option(ChannelOption.AUTO_READ, true).ChildOption(ChannelOption.AUTO_READ, false).Attr(key, "parent").ChildAttr(key, "child");

        try
        {
            var config = bootstrap.Config();
            var clone = bootstrap.Clone();
            Assert.Same(config, bootstrap.Config());
            Assert.Same(parent, config.Group());
            Assert.Same(child, config.ChildGroup());
            Assert.Same(handler, config.Handler());
            Assert.Same(childHandler, config.ChildHandler());
            var options = config.ChildOptions();
            var attributes = config.ChildAttrs();
            Assert.Throws<NotSupportedException>(() => ((IDictionary<ChannelOption, object>)options).Clear());
            Assert.Throws<NotSupportedException>(() => ((IDictionary<IAttributeKey, object>)attributes).Clear());
            bootstrap.ChildOption(ChannelOption.AUTO_READ, true).ChildAttr(key, null).Attr(key, "updated");
            Assert.Equal(false, options[ChannelOption.AUTO_READ]);
            Assert.Equal("child", attributes[key]);
            Assert.Equal(true, config.ChildOptions()[ChannelOption.AUTO_READ]);
            Assert.Empty(config.ChildAttrs());
            Assert.Equal(false, clone.Config().ChildOptions()[ChannelOption.AUTO_READ]);
            Assert.Equal("child", clone.Config().ChildAttrs()[key]);
            Assert.Equal("parent", clone.Config().Attrs()[key]);
            Assert.Equal("updated", config.Attrs()[key]);
            Assert.Contains("childGroup:", config.ToString());
            Assert.Contains("childOptions:", config.ToString());
            Assert.Contains("childHandler:", config.ToString());
            Assert.Equal("ServerBootstrapConfig()", new ServerBootstrap().Config().ToString());
        }
        finally
        {
            await parent.StopAsync();
            await child.StopAsync();
        }
    }

    // CLR: the (InetAddress, int) overloads build new InetSocketAddress(inetHost, inetPort), whose null address is the
    // wildcard, and localAddress/bind(String, int) build SocketUtils.socketAddress(inetHost, inetPort), which looks the
    // host up at once and keeps it unresolved (a DnsEndPoint here) when the lookup fails.
    [Fact]
    public void AddressOverloadsBuildTheSourceSocketAddresses()
    {
        var server = new ServerBootstrap();
        Assert.Equal(new IPEndPoint(IPAddress.Any, 8080), server.LocalAddress(8080).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 8081), server.LocalAddress(IPAddress.Loopback, 8081).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Any, 8082), server.LocalAddress((IPAddress)null, 8082).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 8083), server.LocalAddress("127.0.0.1", 8083).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 8084), server.LocalAddress("[::1]", 8084).Config().LocalAddress());
        var resolved = Assert.IsType<IPEndPoint>(server.LocalAddress("localhost", 8085).Config().LocalAddress());
        Assert.True(IPAddress.IsLoopback(resolved.Address));
        Assert.Equal(8085, resolved.Port);
        // RFC 6761 reserves .invalid, so the lookup fails and the address stays unresolved.
        var unresolved = Assert.IsType<DnsEndPoint>(server.LocalAddress("netty.invalid", 8086).Config().LocalAddress());
        Assert.Equal("netty.invalid", unresolved.Host);
        Assert.Equal(8086, unresolved.Port);
        Assert.Equal("hostname can't be null", Assert.Throws<ArgumentException>(() => server.LocalAddress((string)null, 1)).Message);

        var client = new Bootstrap();
        Assert.Equal(new IPEndPoint(IPAddress.Any, 9080), client.LocalAddress(9080).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 9081), client.LocalAddress("127.0.0.1", 9081).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 9082), client.LocalAddress(IPAddress.Loopback, 9082).Config().LocalAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 9083), client.RemoteAddress(IPAddress.Loopback, 9083).Config().RemoteAddress());
        Assert.Equal(new IPEndPoint(IPAddress.Any, 9084), client.RemoteAddress((IPAddress)null, 9084).Config().RemoteAddress());
        // remoteAddress(String, int) stays unresolved (InetSocketAddress.createUnresolved) for the resolver.
        Assert.IsType<DnsEndPoint>(client.RemoteAddress("127.0.0.1", 9085).Config().RemoteAddress());
    }

    [Fact]
    public async Task BindByHostOrAddressBindsTheResolvedAddressAndAnUnresolvedHostFails()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var token = TestContext.Current.CancellationToken;
        var channels = new List<IChannel>();

        try
        {
            ServerBootstrap NewServer()
            {
                return new ServerBootstrap().Group(group).Channel<NioServerSocketChannel>().ChildHandler(new ChannelInboundHandlerAdapter());
            }

            channels.Add(await NewServer().BindAsync("127.0.0.1", 0, token));
            channels.Add(await NewServer().BindAsync(IPAddress.Loopback, 0, token));

            Bootstrap NewClient()
            {
                return new Bootstrap().Group(group).Channel<NioDatagramChannel>().Handler(new ChannelInboundHandlerAdapter());
            }

            channels.Add(await NewClient().BindAsync("127.0.0.1", 0, token));
            channels.Add(await NewClient().BindAsync(IPAddress.Loopback, 0, token));

            foreach (IChannel channel in channels)
            {
                var local = Assert.IsType<IPEndPoint>(channel.LocalAddress());
                Assert.Equal(IPAddress.Loopback, local.Address);
                Assert.NotEqual(0, local.Port);
            }

            // The JDK refuses to bind an unresolved address (UnresolvedAddressException, an IllegalArgumentException).
            Task<IChannel> unresolved = NewServer().BindAsync("netty.invalid", 0, token);
            Assert.IsAssignableFrom<ArgumentException>(await Record.ExceptionAsync(() => unresolved));
        }
        finally
        {
            foreach (IChannel channel in channels)
            {
                await channel.CloseAsync();
            }

            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }
    }
}
