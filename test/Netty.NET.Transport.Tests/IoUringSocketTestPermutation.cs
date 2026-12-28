/*
 * Copyright 2024 The Netty Project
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
using System.Net.Sockets;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

internal sealed class IoUringSocketTestPermutation : SocketTestPermutation
{
    internal new static readonly IoUringSocketTestPermutation INSTANCE = new();
    private static readonly IEventLoopGroup IO_URING_GROUP = NewGroup(false);
    private static readonly IEventLoopGroup IO_URING_INCREMENTAL_GROUP = NewGroup(true);

    internal const short BGID = 0;

    public List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> DomainSocket()
    {
        return Combo(ServerDomainSocket(), ClientDomainSocket());
    }

    public List<IBootstrapFactory<ServerBootstrap>> ServerDomainSocket()
    {
        return new List<IBootstrapFactory<ServerBootstrap>>
        {
            new BootstrapFactory<ServerBootstrap>(() => new ServerBootstrap().Group(IO_URING_GROUP)
                    .Channel<IoUringServerDomainSocketChannel>()),
        };
    }

    public List<IBootstrapFactory<Bootstrap>> ClientDomainSocket()
    {
        return new List<IBootstrapFactory<Bootstrap>>
        {
            new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(IO_URING_GROUP)
                    .Channel<IoUringDomainSocketChannel>()),
        };
    }

    public static UnixDomainSocketEndPoint NewDomainSocketAddress()
    {
        return DomainSocketSourceTest.NewAddress();
    }

    public static UnixDomainSocketEndPoint NewAbstractSocketAddress()
    {
        return new UnixDomainSocketEndPoint("\0netty_test_abstract_" + Guid.NewGuid().ToString("N"));
    }

    private static IoUringIoHandlerConfig BuildConfig(bool incremental)
    {
        var config = new IoUringIoHandlerConfig();
        if (IoUring.IsRegisterBufferRingSupported())
        {
            config.SetBufferRingConfig(IoUringBufferRingConfig.NewBuilder()
                    .BufferGroupId(BGID)
                    .BufferRingSize(16)
                    .BatchSize(8)
                    .Incremental(incremental)
                    .Allocator(new IoUringFixedBufferRingAllocator(1024))
                    .BatchAllocation(Random.Shared.Next(2) == 1)
                    .Build());
        }

        return config;
    }

    private static IEventLoopGroup NewGroup(bool incremental)
    {
        if (incremental && !IoUring.IsRegisterBufferRingIncSupported())
        {
            return null;
        }

        return new MultiThreadIoEventLoopGroup(NUM_THREADS, new DefaultThreadFactory(incremental ?
                "testsuite-io_uring-group-buffer-ring-incremental" : "testsuite-io_uring-group", true),
                IoUringIoHandler.NewFactory(BuildConfig(incremental)));
    }

    public override List<IBootstrapFactory<Bootstrap>> DatagramSocket()
    {
        return new List<IBootstrapFactory<Bootstrap>>
        {
            new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(IO_URING_GROUP)
                .ChannelFactory(() => new IoUringDatagramChannel(System.Net.Sockets.Socket.OSSupportsIPv6
                    ? SocketProtocolFamily.Inet6 : SocketProtocolFamily.Inet)))
        };
    }

    public override List<IBootstrapComboFactory<Bootstrap, Bootstrap>> Datagram(SocketProtocolFamily family)
    {
        var factories = new List<IBootstrapFactory<Bootstrap>>
        {
            new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(IO_URING_GROUP)
                    .ChannelFactory(() => new IoUringDatagramChannel(family))),
            new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(NIO_GROUP)
                    .ChannelFactory(() => new NioDatagramChannel(family)))
        };

        return Combo(factories, factories);
    }

    public override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> Socket()
    {
        var list = Combo(ServerSocket(), ClientSocket());
        list.RemoveAt(list.Count - 1); // Exclude NIO x NIO.
        return list;
    }

    public override List<IBootstrapFactory<ServerBootstrap>> ServerSocket()
    {
        var servers = new List<IBootstrapFactory<ServerBootstrap>>();
        foreach (var group in Groups())
        {
            servers.Add(new BootstrapFactory<ServerBootstrap>(() =>
                    new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()));
        }

        if (IoUring.IsTcpFastOpenServerSideAvailable())
        {
            foreach (var group in Groups())
            {
                servers.Add(new BootstrapFactory<ServerBootstrap>(() =>
                        new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()
                                .Option(ChannelOption.TCP_FASTOPEN, 5)));
            }
        }

        servers.Add(new BootstrapFactory<ServerBootstrap>(() =>
                new ServerBootstrap().Group(NIO_GROUP).Channel<NioServerSocketChannel>()));
        return servers;
    }

    private static IEnumerable<IEventLoopGroup> Groups()
    {
        yield return IO_URING_GROUP;
        if (IO_URING_INCREMENTAL_GROUP != null)
        {
            yield return IO_URING_INCREMENTAL_GROUP;
        }
    }

    internal List<IBootstrapFactory<Bootstrap>> ClientSocketIoUringOnly()
    {
        var clients = new List<IBootstrapFactory<Bootstrap>>();
        foreach (var group in Groups())
        {
            clients.Add(new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(group).Channel<IoUringSocketChannel>()));
        }

        return clients;
    }

    public override List<IBootstrapFactory<Bootstrap>> ClientSocketWithFastOpen()
    {
        var factories = ClientSocket();
        if (IoUring.IsTcpFastOpenClientSideAvailable())
        {
            foreach (var group in Groups())
            {
                factories.Insert(factories.Count - 1, new BootstrapFactory<Bootstrap>(() =>
                    new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                        .Option(ChannelOption.TCP_FASTOPEN_CONNECT, true)));
            }
        }

        return factories;
    }

    public override List<IBootstrapFactory<Bootstrap>> ClientSocket()
    {
        var clients = ClientSocketIoUringOnly();
        clients.Add(new BootstrapFactory<Bootstrap>(() => new Bootstrap().Group(NIO_GROUP).Channel<NioSocketChannel>()));
        return clients;
    }
}
