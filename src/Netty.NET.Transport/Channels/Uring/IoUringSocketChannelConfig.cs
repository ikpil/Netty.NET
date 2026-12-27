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

internal sealed class IoUringSocketChannelConfig(IChannel channel, Socket socket)
    : DefaultSocketChannelConfig(channel, socket)
{
    internal const int DISABLE_WRITE_ZERO_COPY = -1;
    private volatile short _bufferGroupId = -1;
    private volatile int _writeZeroCopyThreshold = DISABLE_WRITE_ZERO_COPY;

    public override IReadOnlyDictionary<ChannelOption, object> GetOptions()
    {
        return new Dictionary<ChannelOption, object>(base.GetOptions())
        {
            [IO_URING_BUFFER_GROUP_ID] = GetBufferGroupId(),
            [IO_URING_WRITE_ZERO_COPY_THRESHOLD] = GetWriteZeroCopyThreshold()
        };
    }

    protected override bool TryGetValue(ChannelOption option, out object value)
    {
        if (option == IO_URING_BUFFER_GROUP_ID)
        {
            value = GetBufferGroupId();
            return true;
        }

        if (option == IO_URING_WRITE_ZERO_COPY_THRESHOLD)
        {
            value = GetWriteZeroCopyThreshold();
            return true;
        }

        return base.TryGetValue(option, out value);
    }

    protected override bool SetValue(ChannelOption option, object value)
    {
        if (option == IO_URING_BUFFER_GROUP_ID)
        {
            SetBufferGroupId((short)value);
            return true;
        }

        if (option == IO_URING_WRITE_ZERO_COPY_THRESHOLD)
        {
            SetWriteZeroCopyThreshold((int)value);
            return true;
        }

        return base.SetValue(option, value);
    }

    internal short GetBufferGroupId()
    {
        return _bufferGroupId;
    }

    internal IoUringSocketChannelConfig SetBufferGroupId(short bufferGroupId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bufferGroupId);
        _bufferGroupId = bufferGroupId;
        return this;
    }

    internal int GetWriteZeroCopyThreshold()
    {
        return _writeZeroCopyThreshold;
    }

    internal IoUringSocketChannelConfig SetWriteZeroCopyThreshold(int threshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, DISABLE_WRITE_ZERO_COPY);
        _writeZeroCopyThreshold = threshold;
        return this;
    }

    internal bool ShouldWriteZeroCopy(int amount)
    {
        int threshold = GetWriteZeroCopyThreshold();
        return threshold != DISABLE_WRITE_ZERO_COPY && amount >= threshold;
    }
}
