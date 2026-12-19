/*
 * Copyright 2018 The Netty Project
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

using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using static Netty.NET.Transport.Tests.DomainSocketSourceTest;

namespace Netty.NET.Transport.Tests;

public class DomainSocketOptionSourceTest
{
    [Fact]
    public void TestNioChannelOption()
    {
        RequireDomainSockets();
        using var socket = NewSocket();
        var server = new NioServerDomainSocketChannel(socket);

        try
        {
            int before = socket.ReceiveBufferSize;
            Assert.True(server.Config().TryGetOption(ChannelOption.SO_RCVBUF, out int configured));
            Assert.Equal(before, configured);

            server.Config().SetOption(ChannelOption.SO_RCVBUF, 1 + configured);
            int actual = socket.ReceiveBufferSize;
            Assert.True(server.Config().TryGetOption(ChannelOption.SO_RCVBUF, out int after));
            Assert.Equal(actual, after);
            Assert.NotEqual(before, after);
        }
        finally
        {
            server.CloseForcibly();
        }
    }

    [Fact]
    public void TestGetOptions()
    {
        RequireDomainSockets();
        var server = new NioServerDomainSocketChannel();

        try
        {
            server.Config().GetOptions();
        }
        finally
        {
            server.CloseForcibly();
        }
    }
}
