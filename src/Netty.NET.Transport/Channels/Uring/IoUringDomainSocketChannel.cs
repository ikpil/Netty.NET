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

using System.Net.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringDomainSocketChannel : AbstractIoUringStreamChannel
{
    public IoUringDomainSocketChannel() : base(null, NewDomainSocket(), false)
    {
    }

    internal IoUringDomainSocketChannel(IChannel parent, Socket socket) : base(parent, socket, true)
    {
    }

    protected override bool AllowMultiShotPollIn()
    {
        return false;
    }

    protected override bool SocketIsEmpty(int flags)
    {
        return IoUring.IsUnixDomainSocketInqSupported() && base.SocketIsEmpty(flags);
    }

    protected override bool ShouldCompleteReadLoop(int flags, bool multishot)
    {
        // Without SO_INQ only one-shot recv can signal the end of a batch via EAGAIN.
        return IoUring.IsUnixDomainSocketInqSupported() ? SocketIsEmpty(flags) : multishot;
    }
}
