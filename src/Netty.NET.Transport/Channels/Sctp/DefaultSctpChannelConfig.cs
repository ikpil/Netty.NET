/*
 * Copyright 2011 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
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
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels.Sctp.Nio;
using static Netty.NET.Transport.Channels.Sctp.SctpChannelOption;

namespace Netty.NET.Transport.Channels.Sctp;

internal sealed class DefaultSctpChannelConfig : DefaultChannelConfig
{
    private readonly Socket _socket;

    internal DefaultSctpChannelConfig(IChannel channel, Socket socket) : base(channel)
    {
        _socket = socket;
        if (channel is not IServerChannel && PlatformDependent.CanEnableTcpNoDelayByDefault())
        {
            try
            {
                LinuxSctp.SetSctpNoDelay(socket, true);
            }
            catch (SocketException)
            {
                // Some providers do not support SCTP_NODELAY.
            }
        }
    }

    internal int Backlog { get; private set; } = NetUtil.SOMAXCONN;

    public override IReadOnlyDictionary<ChannelOption, object> GetOptions()
    {
        var options = new Dictionary<ChannelOption, object>(base.GetOptions())
        {
            [SCTP_INIT_MAXSTREAMS] = LinuxSctp.GetInitMaxStreams(_socket),
            [ChannelOption.SO_RCVBUF] = _socket.ReceiveBufferSize,
            [ChannelOption.SO_SNDBUF] = _socket.SendBufferSize
        };

        if (Channel is IServerChannel)
        {
            options[ChannelOption.SO_BACKLOG] = Backlog;
        }
        else
        {
            options[SCTP_NODELAY] = LinuxSctp.IsSctpNoDelay(_socket);
        }

        return options;
    }

    protected override bool TryGetValue(ChannelOption option, out object value)
    {
        if (option == SCTP_INIT_MAXSTREAMS)
        {
            value = LinuxSctp.GetInitMaxStreams(_socket);
        }
        else if (option == ChannelOption.SO_RCVBUF)
        {
            value = _socket.ReceiveBufferSize;
        }
        else if (option == ChannelOption.SO_SNDBUF)
        {
            value = _socket.SendBufferSize;
        }
        else if (option == ChannelOption.SO_BACKLOG && Channel is IServerChannel)
        {
            value = Backlog;
        }
        else if (option == SCTP_NODELAY && Channel is not IServerChannel)
        {
            value = LinuxSctp.IsSctpNoDelay(_socket);
        }
        else
        {
            return base.TryGetValue(option, out value);
        }

        return true;
    }

    protected override bool SetValue(ChannelOption option, object value)
    {
        if (option == SCTP_INIT_MAXSTREAMS)
        {
            LinuxSctp.SetInitMaxStreams(_socket, (InitMaxStreams)value);
        }
        else if (option == ChannelOption.SO_RCVBUF)
        {
            _socket.ReceiveBufferSize = (int)value;
        }
        else if (option == ChannelOption.SO_SNDBUF)
        {
            _socket.SendBufferSize = (int)value;
        }
        else if (option == ChannelOption.SO_BACKLOG && Channel is IServerChannel)
        {
            ArgumentOutOfRangeException.ThrowIfNegative((int)value);
            Backlog = (int)value;
        }
        else if (option == SCTP_NODELAY && Channel is not IServerChannel)
        {
            LinuxSctp.SetSctpNoDelay(_socket, (bool)value);
        }
        else
        {
            return base.SetValue(option, value);
        }

        return true;
    }
}
