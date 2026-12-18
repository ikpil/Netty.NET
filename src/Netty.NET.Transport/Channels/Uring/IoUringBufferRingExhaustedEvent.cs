/*
 * Copyright 2025 The Netty Project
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

namespace Netty.NET.Transport.Channels.Uring;

/// <summary>Fired when a read failed because the buffer ring was exhausted.</summary>
public sealed class IoUringBufferRingExhaustedEvent
{
    private readonly short _bufferGroupId;

    internal IoUringBufferRingExhaustedEvent(short bufferGroupId)
    {
        _bufferGroupId = bufferGroupId;
    }

    public short BufferGroupId()
    {
        return _bufferGroupId;
    }

    public override string ToString()
    {
        return FormattableString.Invariant($"BufferRingExhaustedEvent{{bufferGroupId={_bufferGroupId}}}");
    }

    public override int GetHashCode()
    {
        return _bufferGroupId;
    }

    public override bool Equals(object obj)
    {
        return obj is IoUringBufferRingExhaustedEvent other && _bufferGroupId == other._bufferGroupId;
    }
}
