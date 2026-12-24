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
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051 // Independent cleanup.
public class DomainSocketSourceTest
{
    [Fact]
    public void AccessParent()
    {
        RequireDomainSockets();
        var parent = new NioServerDomainSocketChannel();
        using var socket = NewSocket();
        var child = new NioDomainSocketChannel(parent, socket);

        try
        {
            Assert.Same(parent, child.Parent());
        }
        finally
        {
            child.CloseForcibly();
            parent.CloseForcibly();
        }
    }

    [Fact]
    public async Task TestCloseOnError()
    {
        RequireDomainSockets();
        using var socket = NioServerDomainSocketChannel.NewChannel();
        var server = new ProbeServer(socket);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            await group.RegisterAsync(server);
            await server.BindAsync(NewAddress());
            Assert.False(server.ShouldClose(new IOException()));
            await server.CloseAsync();
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact]
    public async Task TestIsActiveFalseAfterClose()
    {
        RequireDomainSockets();
        var server = new NioServerDomainSocketChannel();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            await group.RegisterAsync(server);
            await server.BindAsync(NewAddress());
            Assert.True(server.IsActive());
            Assert.True(server.IsOpen());
            await server.CloseAsync();
            Assert.False(server.IsOpen());
            Assert.False(server.IsActive());
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestCreateChannelFromJdkChannel(bool bindSocket)
    {
        RequireDomainSockets();
        using var socket = NioServerDomainSocketChannel.NewChannel();

        if (bindSocket)
        {
            socket.Bind(NewAddress());
            socket.Listen(128);
        }

        var server = new NioServerDomainSocketChannel(socket);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            await group.RegisterAsync(server);
            Assert.True(server.IsOpen());
            Assert.Equal(bindSocket, server.IsActive());
            await server.CloseAsync();
            Assert.False(server.IsOpen());
            Assert.False(server.IsActive());
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task TestPeerCreds()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux SO_PEERCRED.");
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = NewSocket();
        using var client = NewSocket();
        UnixDomainSocketEndPoint address = NewAddress();
        listener.Bind(address);
        listener.Listen(1);

        await client.ConnectAsync(address, cancellationToken);
        Assert.True(client.Connected);
        using Socket accepted = await listener.AcceptAsync(cancellationToken);
        PeerCredentials listenerInfo = LinuxSocketOptions.GetPeerCredentials(listener);
        Assert.NotEqual(-1, listenerInfo.Uid());

        var channel = new NioDomainSocketChannel(accepted);
        try
        {
            PeerCredentials peer = channel.PeerCredentials();
            Assert.Equal(Environment.ProcessId, peer.Pid());
            Assert.Equal(listenerInfo.Uid(), peer.Uid());
            int[] groups = peer.Gids();
            Assert.Equal(Assert.Single(listenerInfo.Gids()), Assert.Single(groups));
            int gid = groups[0];
            groups[0] = -1;
            Assert.Equal(gid, Assert.Single(peer.Gids()));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestPeerCredentialsUnsupportedPlatform()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Peer credentials supported.");
        RequireDomainSockets();
        var channel = new NioDomainSocketChannel();

        try
        {
            Assert.Throws<PlatformNotSupportedException>(() => channel.PeerCredentials());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestUdsPathname()
    {
        RequireDomainSockets();
        const int pathOffset = 2;
        const int windowsPathCapacity = 108;
        byte[] path = "/tmp/test.sock"u8.ToArray();
        var endpoint = new UnixDomainSocketEndPoint("/tmp/test.sock");
        var address = endpoint.Serialize();
        int expectedSize = pathOffset + (OperatingSystem.IsWindows() ? windowsPathCapacity : path.Length + 1);

        Assert.Equal(expectedSize, address.Size);
        Assert.Equal(AddressFamily.Unix, address.Family);
        Assert.Equal(path, address.Buffer.Span.Slice(pathOffset, path.Length).ToArray());
        Assert.Equal(0, address.Buffer.Span[pathOffset + path.Length]);
    }

    [Fact]
    public void TestUdsAbstractNamespace()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Abstract Unix domain sockets require Linux.");
        RequireDomainSockets();
        const int pathOffset = 2;
        byte[] name = "\0test-abstract-socket"u8.ToArray();
        var endpoint = new UnixDomainSocketEndPoint("\0test-abstract-socket");
        var address = endpoint.Serialize();

        Assert.Equal(pathOffset + name.Length, address.Size);
        Assert.Equal(AddressFamily.Unix, address.Family);
        Assert.Equal(name, address.Buffer.Span.Slice(pathOffset, name.Length).ToArray());
        Assert.Equal(0, address.Buffer.Span[pathOffset]);
    }

    [Fact(Timeout = 10000)]
    public async Task TestPeerPID()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Requires Darwin LOCAL_PEERPID.");
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = NewSocket();
        using var client = NewSocket();
        UnixDomainSocketEndPoint address = NewAddress();
        listener.Bind(address);
        listener.Listen(1);

        // PID of client socket is expected to be 0 before connection.
        Assert.Equal(0, UnixSocketOptions.GetPeerCredentials(client).Pid());
        await client.ConnectAsync(address, cancellationToken);
        Assert.True(client.Connected);

        using Socket accepted = await listener.AcceptAsync(cancellationToken);
        Assert.False(accepted.SafeHandle.IsInvalid);
        var channel = new NioDomainSocketChannel(accepted);

        try
        {
            PeerCredentials pc = channel.PeerCredentials();
            Assert.NotEqual(0, pc.Pid());
            Assert.NotEqual(0, UnixSocketOptions.GetPeerCredentials(client).Pid());
            // Server socket FDs should not have pid field set.
            Assert.Equal(0, UnixSocketOptions.GetPeerCredentials(listener).Pid());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    // Supplemental Darwin check for KQueueSocketTest.testPeerCreds.
    [Fact(Timeout = 10000)]
    public async Task TestPeerCredsOnMacOS()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Requires Darwin LOCAL_PEERCRED.");
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = NewSocket();
        using var client = NewSocket();
        UnixDomainSocketEndPoint address = NewAddress();
        listener.Bind(address);
        listener.Listen(1);

        await client.ConnectAsync(address, cancellationToken);
        Assert.True(client.Connected);
        using Socket accepted = await listener.AcceptAsync(cancellationToken);

        // The pinned JNI call reads SO_DEBUG, which ends before xucred.cr_uid.
        const int solLocal = 0;
        const int localPeerCred = 1;
        var credentials = new byte[76];
        int length = listener.GetRawSocketOption(UnixSocketOptions.BsdSolSocket, localPeerCred, credentials);
        Assert.Equal(sizeof(int), length);

        var error = Assert.Throws<SocketException>(() =>
            listener.GetRawSocketOption(solLocal, localPeerCred, credentials));
        Assert.Equal(SocketError.NotConnected, error.SocketErrorCode);

        PeerCredentials listenerInfo = UnixSocketOptions.GetPeerCredentials(listener);
        Assert.Equal(-1, listenerInfo.Uid());
        Assert.Empty(listenerInfo.Gids());

        var channel = new NioDomainSocketChannel(accepted);
        try
        {
            PeerCredentials peer = channel.PeerCredentials();
            Assert.NotEqual(-1, peer.Uid());
            Assert.Equal(GetEffectiveUserId(), peer.Uid());
            Assert.Equal(GetEffectiveGroupId(), peer.Gids()[0]);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern int GetEffectiveUserId();

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern int GetEffectiveGroupId();

    internal static Socket NewSocket()
    {
        return new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    }

    internal static UnixDomainSocketEndPoint NewAddress()
    {
        return new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
    }

    internal static void RequireDomainSockets()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            Assert.Skip("This host does not support Unix domain sockets.");
        }
    }

    // Override just to to be able to call directly via unit tests.
    private sealed class ProbeServer(Socket socket) : NioServerDomainSocketChannel(socket)
    {
        internal bool ShouldClose(Exception error)
        {
            return CloseOnReadError(error);
        }
    }
}
