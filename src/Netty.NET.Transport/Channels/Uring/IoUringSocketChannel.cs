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
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

// Accepted TCP sockets only. Outbound connect is a separate io_uring operation.
internal sealed class IoUringSocketChannel : AbstractIoUringStreamChannel, ISocketChannel
{
    internal IoUringSocketChannel(IChannel parent, Socket socket) : base(parent, socket, true)
    {
    }

    protected override IChannelConfig NewConfig()
    {
        return new DefaultSocketChannelConfig(this, Socket);
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }

    protected override Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }
}
