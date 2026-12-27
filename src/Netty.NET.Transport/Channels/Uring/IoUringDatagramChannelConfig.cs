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
using Netty.NET.Transport.Channels.Sockets;
using static Netty.NET.Transport.Channels.Uring.IoUringChannelOption;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringDatagramChannelConfig : DefaultDatagramChannelConfig
{
    private volatile int _maxDatagramPayloadSize;

    internal IoUringDatagramChannelConfig(IoUringDatagramChannel channel, Socket socket)
        : base(channel, socket, socket.AddressFamily == AddressFamily.InterNetworkV6 && socket.DualMode)
    {
    }

    public override IReadOnlyDictionary<ChannelOption, object> GetOptions()
    {
        return new Dictionary<ChannelOption, object>(base.GetOptions())
        {
            [MAX_DATAGRAM_PAYLOAD_SIZE] = GetMaxDatagramPayloadSize()
        };
    }

    protected override bool TryGetValue(ChannelOption option, out object value)
    {
        if (option == MAX_DATAGRAM_PAYLOAD_SIZE)
        {
            value = GetMaxDatagramPayloadSize();
            return true;
        }

        return base.TryGetValue(option, out value);
    }

    protected override bool SetValue(ChannelOption option, object value)
    {
        if (option == MAX_DATAGRAM_PAYLOAD_SIZE)
        {
            SetMaxDatagramPayloadSize((int)value);
            return true;
        }

        return base.SetValue(option, value);
    }

    internal int GetMaxDatagramPayloadSize()
    {
        return _maxDatagramPayloadSize;
    }

    internal void SetMaxDatagramPayloadSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        _maxDatagramPayloadSize = size;
    }
}
