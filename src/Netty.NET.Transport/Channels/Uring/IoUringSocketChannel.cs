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

using System.Net;
using System.Net.Sockets;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringSocketChannel : AbstractIoUringStreamChannel, ISocketChannel
{
    public IoUringSocketChannel() : base(null, NewStreamSocket(), false)
    {
    }

    internal IoUringSocketChannel(IChannel parent, Socket socket) : base(parent, socket, true)
    {
    }

    protected override EndPoint LocalAddress0()
    {
        // Native connect bypasses the System.Net.Sockets endpoint cache.
        return IsActive() ? AbstractNioChannel.Normalize(LinuxSocketOptions.GetLocalEndpoint(Socket)) : base.LocalAddress0();
    }
}
