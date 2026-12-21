/*
 * Copyright 2012 The Netty Project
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

/*
 * Copyright 2021 The Netty Project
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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class DatagramMulticastSourceTest : AbstractDatagramTest
{
#pragma warning disable xUnit1051 // The source's sync()/await() calls and its channel teardown take no cancellation.
    [Fact]
    public async Task TestMulticast()
    {
        await Run(TestContext.Current, TestMulticast0);
    }

    protected virtual async Task TestMulticast0(Bootstrap sb, Bootstrap cb)
    {
        NetworkInterface iface = MulticastNetworkInterface();
        Assert.SkipUnless(iface != null, "No NetworkInterface found that supports multicast and " +
                             SocketInternetProtocalFamily());

        MulticastTestHandler mhandler = new MulticastTestHandler();

        sb.Handler(new NothingSentHandler());

        cb.Handler(mhandler);

        sb.Option(ChannelOption.IP_MULTICAST_IF, iface);
        sb.Option(ChannelOption.SO_REUSEADDR, true);

        cb.Option(ChannelOption.IP_MULTICAST_IF, iface);
        cb.Option(ChannelOption.SO_REUSEADDR, true);

        IPEndPoint routableAddress = MixedFamily ? await BoundSenderRouteFailure(sb, iface) : null;

        IDatagramChannel sc = null;

        int attempts = 5;
        Task<IChannel> clientFuture;

        do
        {
            if (sc != null)
            {
                await sc.CloseAsync();
            }

            sc = (IDatagramChannel) await sb.BindAsync(routableAddress ?? NewSocketAddress(iface));
            // CLR: OioDatagramChannel is deprecated-not-ported, so no channel takes the source's OIO early return:
            // skip the test for OIO, as it fails because of
            // No route to host which makes no sense.
            // Maybe a JDK bug ?
            AssertNetworkInterface(iface, ((IDatagramChannelConfig) sc.Config()).GetNetworkInterface());
            AssertInterfaceAddress(iface, ((IDatagramChannelConfig) sc.Config()).GetInterface());

            IPEndPoint addr = (IPEndPoint) sc.LocalAddress();
            cb.LocalAddress(new IPEndPoint(IPAddress.Any, addr.Port));
            clientFuture = cb.BindAsync();
            // CLR: ChannelFuture.await() waits without rethrowing a failure; ConfigureAwaitOptions.SuppressThrowing
            // "Avoids throwing an exception at the completion of awaiting a Task that ends in the Faulted or Canceled
            // state" (https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.configureawaitoptions).
            await ((Task) clientFuture).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        } while (!clientFuture.IsCompletedSuccessfully && --attempts > 0);

        IDatagramChannel cc = (IDatagramChannel) await clientFuture;
        AssertNetworkInterface(iface, ((IDatagramChannelConfig) cc.Config()).GetNetworkInterface());
        AssertInterfaceAddress(iface, ((IDatagramChannelConfig) cc.Config()).GetInterface());

        IPEndPoint groupAddress = GroupSocketAddress(iface, ((IPEndPoint) sc.LocalAddress()).Port);

        await cc.JoinGroupAsync(groupAddress, iface);

        await sc.WriteAndFlushAsync(new DatagramPacket(Unpooled.CopyInt(1), groupAddress));
        Assert.True(await mhandler.Await());

        // leave the group
        await cc.LeaveGroupAsync(groupAddress, iface);

        // sleep a second to make sure we left the group
        // CLR: Thread.sleep is Task.Delay, which "Creates a task that completes after a specified number of
        // milliseconds" (https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.delay), so the
        // asynchronous body does not block a thread.
        await Task.Delay(1000);

        // we should not receive a message anymore as we left the group before
        await sc.WriteAndFlushAsync(new DatagramPacket(Unpooled.CopyInt(1), groupAddress));

        if (MixedFamily)
        {
            await Task.Delay(200);
        }

        await mhandler.Await();

        ((IDatagramChannelConfig) cc.Config()).SetLoopbackModeDisabled(false);
        ((IDatagramChannelConfig) sc.Config()).SetLoopbackModeDisabled(false);

        Assert.False(((IDatagramChannelConfig) cc.Config()).IsLoopbackModeDisabled());
        Assert.False(((IDatagramChannelConfig) sc.Config()).IsLoopbackModeDisabled());

        ((IDatagramChannelConfig) cc.Config()).SetLoopbackModeDisabled(true);
        ((IDatagramChannelConfig) sc.Config()).SetLoopbackModeDisabled(true);

        Assert.True(((IDatagramChannelConfig) cc.Config()).IsLoopbackModeDisabled());
        Assert.True(((IDatagramChannelConfig) sc.Config()).IsLoopbackModeDisabled());

        // awaitUninterruptibly() waits without rethrowing a failure, as ConfigureAwaitOptions.SuppressThrowing.
        await sc.CloseAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await cc.CloseAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [Fact]
    public async Task TestMulticastWithWildcardLocalAddress()
    {
        await Run(TestContext.Current, TestMulticastWithWildcardLocalAddress0);
    }

    private async Task TestMulticastWithWildcardLocalAddress0(Bootstrap sb, Bootstrap cb)
    {
        NetworkInterface iface = MulticastNetworkInterface();
        Assert.SkipUnless(iface != null, "No NetworkInterface found that supports multicast and " +
                SocketInternetProtocalFamily());

        cb.Handler(new ChannelInboundHandlerAdapter());
        cb.Option(ChannelOption.IP_MULTICAST_IF, iface);
        cb.Option(ChannelOption.SO_REUSEADDR, true);

        // A wildcard bind cannot identify the interface. Use IP_MULTICAST_IF for all three operations.
        IDatagramChannel cc = (IDatagramChannel)await cb.BindAsync(NewAnySocketAddress());
        try
        {
            IPAddress groupAddress = IPAddress.Parse(GroupAddress());
            await cc.JoinGroupAsync(groupAddress);

            Task blockFuture = cc.BlockAsync(groupAddress, SourceAddress());
            await blockFuture.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!blockFuture.IsCompletedSuccessfully)
            {
                Assert.IsAssignableFrom<NotSupportedException>(blockFuture.Exception?.InnerException);
            }

            await cc.LeaveGroupAsync(groupAddress);
        }
        finally
        {
            await cc.CloseAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static void AssertNetworkInterface(NetworkInterface expected, NetworkInterface actual)
    {
        Assert.Equal(expected.Id, actual.Id);
    }

    private static void AssertInterfaceAddress(NetworkInterface networkInterface, IPAddress expected)
    {
        foreach (UnicastIPAddressInformation address in networkInterface.GetIPProperties().UnicastAddresses)
        {
            if (expected.Equals(address.Address))
            {
                return;
            }
        }

        Assert.Fail();
    }

    [Sharable]
    private sealed class MulticastTestHandler : SimpleChannelInboundHandler<DatagramPacket>
    {
        private readonly TaskCompletionSource latch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private bool done;
        private volatile bool fail;

        protected override void ChannelRead0(IChannelHandlerContext ctx, DatagramPacket msg)
        {
            if (done)
            {
                fail = true;
            }

            Assert.Equal(1, msg.Content().ReadInt());

            latch.TrySetResult();

            // mark the handler as done as we only are supposed to receive one message
            done = true;
        }

        public async Task<bool> Await()
        {
            bool success;

            try
            {
                await latch.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                success = true;
            }
            catch (TimeoutException)
            {
                success = false;
            }

            if (fail)
            {
                // fail if we receive an message after we are done
                Assert.Fail();
            }

            return success;
        }
    }

    protected override List<TestsuitePermutation.IBootstrapComboFactory<Bootstrap, Bootstrap>> NewFactories()
    {
        return SocketTestPermutation.INSTANCE.Datagram(SocketInternetProtocalFamily());
    }

    private IPEndPoint NewAnySocketAddress()
    {
        switch (SocketInternetProtocalFamily())
        {
            case Channels.Sockets.SocketProtocolFamily.Inet:
                return new IPEndPoint(IPAddress.Parse("0.0.0.0"), 0);
            case Channels.Sockets.SocketProtocolFamily.Inet6:
                return new IPEndPoint(IPAddress.Parse("::"), 0);
            default:
                throw new UnreachableException();
        }
    }

    private IPEndPoint NewSocketAddress(NetworkInterface iface)
    {
        foreach (UnicastIPAddressInformation addressInformation in iface.GetIPProperties().UnicastAddresses)
        {
            IPAddress address = addressInformation.Address;
            if (IsSupported(SocketInternetProtocalFamily(), address))
            {
                return new IPEndPoint(address, 0);
            }
        }

        throw new UnreachableException();
    }

    private NetworkInterface MulticastNetworkInterface()
    {
        foreach (NetworkInterface iface in NetUtil.NETWORK_INTERFACES)
        {
            if (iface.OperationalStatus == OperationalStatus.Up && iface.SupportsMulticast)
            {
                if (GroupInternetProtocalFamily() == Channels.Sockets.SocketProtocolFamily.Inet &&
                        !iface.GetIPProperties().UnicastAddresses.Any(
                                a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation addressInformation in iface.GetIPProperties().UnicastAddresses)
                {
                    IPAddress address = addressInformation.Address;
                    if (IsSupported(SocketInternetProtocalFamily(), address))
                    {
                        IPEndPoint anyAddress = NewAnySocketAddress();
                        Socket socket = new Socket(anyAddress.AddressFamily, SocketType.Dgram, ProtocolType.Udp);

                        if (MixedFamily)
                        {
                            socket.DualMode = true;
                        }

                        socket.Bind(anyAddress);
                        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                        SetNetworkInterface(socket, iface);

                        try
                        {
                            socket.SendTo(new byte[] { 1, 2, 3, 4 }, 4, SocketFlags.None,
                                    GroupSocketAddress(iface, 12345));
                            return iface;
                        }
                        catch (SocketException)
                        {
                            // Try the next interface
                        }
                        finally
                        {
                            socket.Close();
                        }
                    }
                }
            }
        }

        return null;
    }

    private void SetNetworkInterface(Socket socket, NetworkInterface iface)
    {
        if (GroupInternetProtocalFamily() == Channels.Sockets.SocketProtocolFamily.Inet)
        {
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                    InterfaceAddress(iface, AddressFamily.InterNetwork).GetAddressBytes());
        }
        else
        {
            socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface,
                    iface.GetIPProperties().GetIPv6Properties().Index);
        }
    }

    private IPAddress SourceAddress()
    {
        return IPAddress.Parse(GroupInternetProtocalFamily() == Channels.Sockets.SocketProtocolFamily.Inet
                ? "192.0.2.1" : "2001:db8::1");
    }

    private string GroupAddress()
    {
        return GroupInternetProtocalFamily() == Channels.Sockets.SocketProtocolFamily.Inet ?
                "230.0.0.1" : "FF01:0:0:0:0:0:0:101";
    }

    private IPEndPoint GroupSocketAddress(NetworkInterface iface, int port)
    {
        IPAddress address = IPAddress.Parse(GroupAddress());
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            address.ScopeId = iface.GetIPProperties().GetIPv6Properties().Index;
        }

        return new IPEndPoint(address, port);
    }

    private static IPAddress InterfaceAddress(NetworkInterface iface, AddressFamily family)
    {
        return iface.GetIPProperties().UnicastAddresses.First(a => a.Address.AddressFamily == family).Address;
    }

    private bool MixedFamily => SocketInternetProtocalFamily() != GroupInternetProtocalFamily();

    // CLR: see TestMulticast0. Returns the IPv6 wildcard to bind instead of the interface address when a socket bound
    // to that address cannot route the INET group (BoundSenderRouteError),
    // after verifying that the channel reports the same error and stays open.
    private async Task<IPEndPoint> BoundSenderRouteFailure(Bootstrap sb, NetworkInterface iface)
    {
        IPEndPoint bindAddress = NewSocketAddress(iface);
        IPEndPoint multicast = GroupSocketAddress(iface, 12345);
        if (BoundSenderRouteError(iface, bindAddress.Address, multicast.Address) is not { } routeError)
        {
            return null;
        }

        IChannel server = await sb.BindAsync(bindAddress);

        try
        {
            SocketException failure = await Assert.ThrowsAsync<SocketException>(() => server.WriteAndFlushAsync(
                    new DatagramPacket(Unpooled.CopyInt(1), multicast)));
            Assert.Equal(routeError, failure.SocketErrorCode);
            Assert.True(server.IsOpen());
        }
        finally
        {
            await server.CloseAsync();
        }

        return new IPEndPoint(IPAddress.IPv6Any, 0);
    }

    private async Task RunMulticastAsync(bool adaptive, AddressFamily family, bool mixed = false)
    {
        Assert.SkipUnless(GetType() == typeof(DatagramMulticastSourceTest),
                "EpollDatagramMulticastIpv6WithIpv4AddrTest extends DatagramMulticastTest only.");
        FamilyOverrideTest test = new FamilyOverrideTest(family, mixed,
                TestsuitePermutation.Allocator()[adaptive ? 1 : 0]);
        await test.Run(TestContext.Current, test.TestMulticast0);
    }

    private sealed class FamilyOverrideTest : DatagramMulticastSourceTest
    {
        private readonly SocketProtocolFamily socketFamily;
        private readonly SocketProtocolFamily groupFamily;
        private readonly IByteBufAllocator allocator;

        public FamilyOverrideTest(AddressFamily family, bool mixed, IByteBufAllocator allocator)
        {
            socketFamily = family == AddressFamily.InterNetworkV6 ?
                    Channels.Sockets.SocketProtocolFamily.Inet6 : Channels.Sockets.SocketProtocolFamily.Inet;
            groupFamily = mixed ? Channels.Sockets.SocketProtocolFamily.Inet : socketFamily;
            this.allocator = allocator;
        }

        protected override List<IByteBufAllocator> NewAllocators()
        {
            return new List<IByteBufAllocator> { allocator };
        }

        protected override SocketProtocolFamily GroupInternetProtocalFamily()
        {
            return groupFamily;
        }

        protected override SocketProtocolFamily SocketInternetProtocalFamily()
        {
            return socketFamily;
        }
    }

    private sealed class NothingSentHandler : SimpleChannelInboundHandler<object>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, object msg)
        {
            // Nothing will be sent.
        }

        public override bool IsSharable()
        {
            return true;
        }
    }
#pragma warning restore xUnit1051

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TestMixedFamilyMulticast(bool adaptive)
    {
        if (!OperatingSystem.IsLinux() || !Socket.OSSupportsIPv6)
        {
            Assert.Skip("Requires a Linux dual-mode socket.");
        }

        return RunMulticastAsync(adaptive, AddressFamily.InterNetworkV6, mixed: true);
    }

    private static SocketError? BoundSenderRouteError(NetworkInterface iface, IPAddress source, IPAddress multicast)
    {
        using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        socket.Bind(new IPEndPoint(source, 0));
        SetIPv4MulticastInterface(socket, iface);

        try
        {
            socket.SendTo(new byte[4], new IPEndPoint(multicast, 12345));
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.NetworkUnreachable)
        {
            return error.SocketErrorCode;
        }

        return null;
    }

    private static void SetIPv4MulticastInterface(Socket socket, NetworkInterface iface)
    {
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
            InterfaceAddress(iface, AddressFamily.InterNetwork).GetAddressBytes());
    }
}
