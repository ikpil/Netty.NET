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

using System.Net.Sockets;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Tests;

public abstract class AbstractNioChannelTest<TChannel, TOption> where TChannel : AbstractNioChannel
{
    protected abstract TChannel NewNioChannel();

    protected abstract Socket JdkChannel(TChannel channel);

    protected abstract (ChannelOption<TOption> Option, TOption Value) NewInvalidOption();

    [Fact]
    public void TestNioChannelOption()
    {
        TChannel channel = NewNioChannel();
        try
        {
            Socket socket = JdkChannel(channel);
            ChannelOption<bool> option = ChannelOption.SO_REUSEADDR;
            bool value1 = (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress) != 0;
            Assert.True(channel.Config().TryGetOption(option, out bool value2));
            Assert.Equal(value1, value2);

            channel.Config().SetOption(option, !value2);
            bool value3 = (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress) != 0;
            Assert.True(channel.Config().TryGetOption(option, out bool value4));
            Assert.Equal(value3, value4);
            Assert.NotEqual(value1, value4);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestInvalidNioChannelOption()
    {
        TChannel channel = NewNioChannel();
        try
        {
            // The typed configuration API validates the value before checking option support.
            var (option, value) = NewInvalidOption();
            Assert.False(channel.Config().SetOption(option, value));
            Assert.False(channel.Config().TryGetOption(option, out _));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestGetOptions()
    {
        TChannel channel = NewNioChannel();
        try
        {
            channel.Config().GetOptions();
        }
        finally
        {
            channel.CloseForcibly();
        }
    }
}
