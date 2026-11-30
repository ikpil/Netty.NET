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
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Handler.Codec.Dns;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Assert = XunitAssertMessages.AssertM;

namespace Netty.NET.Resolver.Dns.Tests;

/**
 * Tests for the "mirror" name server keys registered by {@link DnsQueryContextManager}: besides the address of the
 * name server itself, the manager also registers the equivalent address of the other IP family so that a response
 * is still matched if its sender address is reported in that other family.
 */
public class DnsQueryContextManagerTest : IDisposable
{
    private const int PORT = 53;

    private readonly EmbeddedChannel channel = new EmbeddedChannel();
    private readonly DnsQueryContextManager manager = new DnsQueryContextManager();

    public void Dispose()
    {
        channel.FinishAndReleaseAll();
    }

    /**
     * Regression test for <a href="https://github.com/netty/netty/issues/18249">#18249</a>.
     *
     * <p>Every address in {@code 127.0.0.0/8} is a loopback address, but only {@code 127.0.0.1} is the IPv4 peer of
     * {@code ::1}. Mirroring all of them to {@code ::1} made two distinct loopback name servers from a GitHub Actions
     * hosted runner's {@code /etc/resolv.conf} collide on the same mirror key.
     */
    [Fact]
    public void DistinctLoopbackNameServersDoNotCollide()
    {
        IPEndPoint first = Address("127.0.0.100");
        IPEndPoint second = Address("127.0.0.53");

        DnsQueryContext firstCtx = NewContext(first);
        DnsQueryContext secondCtx = NewContext(second);

        // Before the fix both name servers were mirrored to ::1:53, causing an assertion on the second add.
        int firstId = manager.Add(first, firstCtx);
        int secondId = manager.Add(second, secondCtx);
        Assert.True(firstId >= 0);
        Assert.True(secondId >= 0);

        // Each name server must keep its own context map.
        Assert.Same(firstCtx, manager.Get(first, firstId));
        Assert.Same(secondCtx, manager.Get(second, secondId));

        // These lookups also detect a collision when assertions in the context manager are disabled.
        IPEndPoint ipv6Loopback = new IPEndPoint(NetUtil.LOCALHOST6, PORT);
        Assert.Null(manager.Get(ipv6Loopback, firstId));
        Assert.Null(manager.Get(ipv6Loopback, secondId));

        // Instead they are mirrored to their own IPv4-compatible IPv6 address.
        Assert.Same(firstCtx, manager.Get(CompatAddress("127.0.0.100"), firstId));
        Assert.Same(secondCtx, manager.Get(CompatAddress("127.0.0.53"), secondId));
    }

    /**
     * The full name server list of a GitHub Actions hosted runner, plus both loopback addresses, must register
     * without any collision.
     */
    [Fact]
    public void ManyNameServersIncludingLoopbackDoNotCollide()
    {
        string[] nameServers = { "127.0.0.100", "127.0.0.53", "168.63.129.16", "127.0.0.1", "::1", "8.8.8.8" };

        foreach (string nameServer in nameServers)
        {
            IPEndPoint nameServerAddr = Address(nameServer);
            DnsQueryContext ctx = NewContext(nameServerAddr);
            int id = manager.Add(nameServerAddr, ctx);

            Assert.True(id >= 0, $"id for {nameServer}");
            Assert.Same(ctx, manager.Get(nameServerAddr, id), $"context for {nameServer}");
        }
    }

    [Fact]
    public void Ipv4LoopbackIsMirroredToIpv6Loopback()
    {
        IPEndPoint nameServerAddr = new IPEndPoint(NetUtil.LOCALHOST4, PORT);
        DnsQueryContext ctx = NewContext(nameServerAddr);

        int id = manager.Add(nameServerAddr, ctx);
        Assert.Same(ctx, manager.Get(new IPEndPoint(NetUtil.LOCALHOST6, PORT), id));
    }

    [Fact]
    public void Ipv6LoopbackIsMirroredToIpv4Loopback()
    {
        IPEndPoint nameServerAddr = new IPEndPoint(NetUtil.LOCALHOST6, PORT);
        DnsQueryContext ctx = NewContext(nameServerAddr);

        int id = manager.Add(nameServerAddr, ctx);
        Assert.Same(ctx, manager.Get(new IPEndPoint(NetUtil.LOCALHOST4, PORT), id));
    }

    [Fact]
    public void Ipv4NameServerIsMirroredToIpv4CompatibleAddress()
    {
        IPEndPoint nameServerAddr = Address("8.8.8.8");
        DnsQueryContext ctx = NewContext(nameServerAddr);

        int id = manager.Add(nameServerAddr, ctx);
        Assert.Same(ctx, manager.Get(CompatAddress("8.8.8.8"), id));
    }

    [Fact]
    public void Ipv4CompatibleNameServerIsMirroredToIpv4Address()
    {
        IPEndPoint nameServerAddr = CompatAddress("8.8.8.8");
        DnsQueryContext ctx = NewContext(nameServerAddr);

        int id = manager.Add(nameServerAddr, ctx);
        Assert.Same(ctx, manager.Get(Address("8.8.8.8"), id));
    }

    /**
     * A name server and its mirror address must share one context map, no matter which of the two is registered
     * first. Otherwise, the two would hand out ids from two independent id spaces for what is the same server.
     */
    [Fact]
    public void MirrorAddressRegisteredFirstSharesContextMap()
    {
        IPEndPoint ipv6Loopback = new IPEndPoint(NetUtil.LOCALHOST6, PORT);
        IPEndPoint ipv4Loopback = new IPEndPoint(NetUtil.LOCALHOST4, PORT);

        DnsQueryContext ipv6Ctx = NewContext(ipv6Loopback);
        DnsQueryContext ipv4Ctx = NewContext(ipv4Loopback);

        int ipv6Id = manager.Add(ipv6Loopback, ipv6Ctx);
        int ipv4Id = manager.Add(ipv4Loopback, ipv4Ctx);
        // The shared context map must not hand out the same id twice.
        Assert.NotEqual(ipv6Id, ipv4Id);

        Assert.Same(ipv6Ctx, manager.Get(ipv4Loopback, ipv6Id));
        Assert.Same(ipv4Ctx, manager.Get(ipv6Loopback, ipv4Id));
    }

    private DnsQueryContext NewContext(IPEndPoint nameServerAddr)
    {
        TaskCompletionSource<IAddressedEnvelope<IDnsResponse, IPEndPoint>> promise = new();
        return new DatagramDnsQueryContext(
                channel,
                nameServerAddr,
                manager,
                NoopDnsQueryLifecycleObserver.INSTANCE,
                /* maxPayLoadSize */ 4096,
                /* recursionDesired */ true,
                /* queryTimeoutMillis */ 5000,
                new DefaultDnsQuestion("netty.io.", DnsRecordType.A),
                Array.Empty<IDnsRecord>(),
                promise,
                /* socketBootstrap */ null,
                /* retryWithTcpOnTimeout */ false,
                /* protection */ null);
    }

    private static IPEndPoint Address(string ip)
    {
        return new IPEndPoint(IPAddress.Parse(ip), PORT);
    }

    /**
     * The IPv4-compatible IPv6 form ({@code ::a.b.c.d}) of the given IPv4 address, built from the raw bytes the
     * same way {@code DnsQueryContextManager} builds its mirror key.
     */
    private static IPEndPoint CompatAddress(string ipv4)
    {
        byte[] b4 = IPAddress.Parse(ipv4).GetAddressBytes();
        byte[] b6 = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, b4[0], b4[1], b4[2], b4[3] };
        IPAddress a6 = new IPAddress(b6);
        Assert.Equal(AddressFamily.InterNetworkV6, a6.AddressFamily);
        return new IPEndPoint(a6, PORT);
    }
}
