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
using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Uring;

/// <summary>Allocates direct receive buffers for a buffer ring.</summary>
public interface IIoUringBufferRingAllocator
{
    ByteBuf Allocate();

    void LastBytesRead(int attempted, int actual);

    /// <summary>The consumer must not escape this method.</summary>
    void AllocateBatch(Action<ByteBuf> consumer, int num)
    {
        AllocateBatch(this, consumer, num);
    }

    // C# cannot invoke a default interface implementation through base.
    internal static void AllocateBatch(IIoUringBufferRingAllocator allocator, Action<ByteBuf> consumer, int num)
    {
        for (int i = 0; i < num; i++)
        {
            consumer(allocator.Allocate());
        }
    }
}
