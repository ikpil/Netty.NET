/*
 * Copyright 2012 The Netty Project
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

namespace Netty.NET.Buffer;

// CLR: this storage type also replaces PooledUnsafeDirectByteBuf. The shared
// bounded Memory/Span kernel resolves each allocation's offset without caching a
// raw address or mutable NIO cursor; a scoped Memory.Pin supplies native interop.
internal sealed class PooledDirectByteBuf : PooledByteBuf
{
    internal PooledDirectByteBuf(PoolDirectArena arena, int initialCapacity, int maxCapacity, PoolThreadCache cache = null)
        : base(arena, initialCapacity, maxCapacity, cache)
    {
    }

    public override bool IsDirect()
    {
        return true;
    }

    public override ByteBuf Copy(int index, int length)
    {
        CheckIndex(index, length);

        ByteBuf copy = Alloc().DirectBuffer(length, MaxCapacity());

        try
        {
            copy.WriteBytes(this, index, length);
            return copy;
        }
        catch
        {
            copy.Release();
            throw;
        }
    }
}
