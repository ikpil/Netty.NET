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
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class SockaddrInTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public void TestIp4()
    {
        LoadJNI();
        Span<byte> buffer = stackalloc byte[64];
        var address = new IPAddress(new byte[] { 10, 10, 10, 10 });
        const int port = 45678;
        Assert.Equal(Native.SIZEOF_SOCKADDR_IN, SockaddrIn.SetIPv4(buffer, address, port));

        IPEndPoint sockAddr = SockaddrIn.GetIPv4(buffer);
        Assert.Equal(address.GetAddressBytes(), sockAddr.Address.GetAddressBytes());
        Assert.Equal(port, sockAddr.Port);
    }

    [Fact]
    public void TestIp6()
    {
        LoadJNI();
        Span<byte> buffer = stackalloc byte[64];
        var address = new IPAddress(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, 12345);
        const int port = 45678;
        Assert.Equal(Native.SIZEOF_SOCKADDR_IN6, SockaddrIn.SetIPv6(buffer, address, port));

        IPEndPoint sockAddr = SockaddrIn.GetIPv6(buffer);
        Assert.Equal(AddressFamily.InterNetworkV6, sockAddr.AddressFamily);
        Assert.Equal(address.GetAddressBytes(), sockAddr.Address.GetAddressBytes());
        Assert.Equal(address.ScopeId, sockAddr.Address.ScopeId);
        Assert.Equal(port, sockAddr.Port);
    }

    [Fact]
    public void TestWriteIp4ReadIpv6Mapped()
    {
        LoadJNI();
        Span<byte> buffer = stackalloc byte[64];
        var address = new IPAddress(new byte[] { 10, 10, 10, 10 });
        const int port = 45678;
        Assert.Equal(Native.SIZEOF_SOCKADDR_IN6, SockaddrIn.SetIPv6(buffer, address, port));

        IPEndPoint sockAddr = SockaddrIn.GetIPv6(buffer);
        Assert.Equal(AddressFamily.InterNetwork, sockAddr.AddressFamily);
        Assert.Equal(address.GetAddressBytes(), sockAddr.Address.GetAddressBytes());
        Assert.Equal(port, sockAddr.Port);
    }
}
