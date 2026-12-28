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
using System.Runtime.InteropServices;
using System.Text;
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

    [Fact]
    public void TestUdsPathname()
    {
        LoadJNI();
        Span<byte> buffer = stackalloc byte[Native.SIZEOF_SOCKADDR_UN];
        const string socketPath = "/tmp/test.sock";
        byte[] pathBytes = Encoding.UTF8.GetBytes(socketPath);

        int expectedLength = Native.SOCKADDR_UN_OFFSETOF_SUN_PATH + pathBytes.Length + 1;
        int actualLength = SockaddrIn.SetUds(buffer, socketPath);
        Assert.Equal(expectedLength, actualLength);

        ushort family = MemoryMarshal.Read<ushort>(buffer[Native.SOCKADDR_UN_OFFSETOF_SUN_FAMILY..]);
        Assert.Equal(Native.AF_UNIX, family);

        Span<byte> sunPath = buffer[Native.SOCKADDR_UN_OFFSETOF_SUN_PATH..];
        Assert.Equal(pathBytes, sunPath[..pathBytes.Length].ToArray());
        Assert.Equal(0, sunPath[pathBytes.Length]);
    }

    [Fact]
    public void TestUdsAbstractNamespace()
    {
        LoadJNI();
        Span<byte> buffer = stackalloc byte[Native.SIZEOF_SOCKADDR_UN];
        const string abstractName = "\0test-abstract-socket";
        byte[] nameBytes = Encoding.UTF8.GetBytes(abstractName);

        int expectedLength = Native.SOCKADDR_UN_OFFSETOF_SUN_PATH + nameBytes.Length;
        int actualLength = SockaddrIn.SetUds(buffer, abstractName);
        Assert.Equal(expectedLength, actualLength);

        ushort family = MemoryMarshal.Read<ushort>(buffer[Native.SOCKADDR_UN_OFFSETOF_SUN_FAMILY..]);
        Assert.Equal(Native.AF_UNIX, family);

        byte[] writtenName = buffer.Slice(Native.SOCKADDR_UN_OFFSETOF_SUN_PATH, nameBytes.Length).ToArray();
        Assert.Equal(nameBytes, writtenName);
        Assert.Equal(0, writtenName[0]);
        Assert.Equal(Native.SOCKADDR_UN_OFFSETOF_SUN_PATH + nameBytes.Length, actualLength);
    }
}
