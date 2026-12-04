/*
 * Copyright 2020 The Netty Project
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
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class LinuxSocketTest
{
    [Fact]
    public void TestBindNonIpv6SocketToInet6AddressThrows()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var channel = new NioSocketChannel(socket);

        try
        {
            Assert.Throws<SocketException>(() => channel.Bind(socket, new IPEndPoint(IPAddress.IPv6Loopback, 0)));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestConnectNonIpv6SocketToInet6AddressThrows()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var channel = new NioSocketChannel(socket);

        try
        {
            Assert.Throws<SocketException>(() => channel.Connect(socket, new IPEndPoint(IPAddress.IPv6Loopback, 1234)));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestUnixDomainSocketTooLongPathFails()
    {
        string path = Path.Combine(Path.GetTempPath(), new string('x', 255));

        var error = Assert.Throws<ArgumentOutOfRangeException>("path", () => new UnixDomainSocketEndPoint(path));
        Assert.Equal(path, error.ActualValue);
    }

    [Fact(Timeout = 10000)]
    public async Task TestUnixAbstractDomainSocket()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Abstract Unix domain sockets require Linux.");

        string name = Guid.NewGuid().ToString();
        var address = new UnixDomainSocketEndPoint("\0" + name);
        var cancellation = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            IChannel channel = await new ServerBootstrap().Group(group).Channel<NioServerDomainSocketChannel>()
                .ChildHandler(new ChannelInboundHandlerAdapter()).BindAsync(address, cancellation);

            var localAddress = Assert.IsType<UnixDomainSocketEndPoint>(channel.LocalAddress());
            Assert.Equal(address.Serialize(), localAddress.Serialize());
            Assert.Equal("@" + name, address.ToString());
            Assert.Equal(address.ToString(), localAddress.ToString());
        }
        finally
        {
            await group.StopAsync();
        }
    }
}
