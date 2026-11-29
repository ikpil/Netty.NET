/*
 * Copyright 2019 The Netty Project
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
using Netty.NET.Common;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class DatagramUnicastIPv6MappedSourceTest : DatagramUnicastIPv6SourceTest
{
    protected override EndPoint NewSocketAddress()
    {
        // macOS can select a dual-mode ephemeral port already in use by an IPv4 socket.
        // Probe both address families before binding the channel.
        SocketException lastError = null;
        for (int i = 0; i < 10; i++)
        {
            int port;
            using (Socket ipv4 = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                ipv4.Bind(new IPEndPoint(IPAddress.Any, 0));
                port = ((IPEndPoint) ipv4.LocalEndPoint).Port;
            }

            using Socket ipv6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
            ipv6.DualMode = true;
            try
            {
                ipv6.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                return new IPEndPoint(IPAddress.Any, port);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                lastError = e;
            }
        }

        throw new InvalidOperationException("Failed to find an available IPv4 and IPv6 port.", lastError);
    }

    protected override IPEndPoint ConvertAnyAddress(IPEndPoint serverAddress)
    {
        IPAddress addr = serverAddress.Address;
        if (IsAnyLocalAddress(addr))
        {
            return new IPEndPoint(NetUtil.LOCALHOST4, serverAddress.Port);
        }

        return serverAddress;
    }

    protected override bool DisconnectMightFail(IDatagramChannel channel)
    {
        // See https://bugs.openjdk.org/browse/JDK-8285515
        // CLR: the source tolerates a failed disconnect only for NioDatagramChannel below Java 20, where OpenJDK's
        // native DatagramChannelImpl.disconnect0 failed with "Invalid argument" on macOS
        // (https://github.com/openjdk/jdk/commit/269eae61894b6bd0a7512045a369b53df747f6e5). This port's
        // NioDatagramChannel disconnects without that JDK code and PlatformDependent.javaVersion() has no CLR
        // counterpart, so only the inherited answer remains, as on Java 20 and later.
        return base.DisconnectMightFail(channel);
    }
}
