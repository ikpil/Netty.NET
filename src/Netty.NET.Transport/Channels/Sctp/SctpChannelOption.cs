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

namespace Netty.NET.Transport.Channels.Sctp;

internal static class SctpChannelOption
{
    internal static readonly ChannelOption<bool> SCTP_NODELAY =
            ChannelOption.ValueOf<bool>(typeof(SctpChannelOption), nameof(SCTP_NODELAY));

    internal static readonly ChannelOption<InitMaxStreams> SCTP_INIT_MAXSTREAMS =
            ChannelOption.ValueOf<InitMaxStreams>(typeof(SctpChannelOption), nameof(SCTP_INIT_MAXSTREAMS));
}

internal readonly record struct InitMaxStreams(ushort MaxInStreams, ushort MaxOutStreams)
{
    internal static InitMaxStreams Create(int maxInStreams, int maxOutStreams)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxInStreams);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxInStreams, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOutStreams);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxOutStreams, ushort.MaxValue);
        return new InitMaxStreams((ushort)maxInStreams, (ushort)maxOutStreams);
    }
}
