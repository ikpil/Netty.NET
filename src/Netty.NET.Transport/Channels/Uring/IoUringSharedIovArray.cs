/*
 * Copyright 2026 The Netty Project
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
using Netty.NET.Common;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringSharedIovArray
{
    private readonly NativeMemoryOwner _cleanable;
    private readonly int _numEntries;
    private int _current;
    private IovArray _last;

    internal IoUringSharedIovArray(int numEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numEntries);
        _numEntries = numEntries;
        _cleanable = NativeMemoryAllocator.Shared.Allocate(checked(numEntries * IovArray.IOV_SIZE), clear: true);
    }

    private int NextStart()
    {
        return _last == null ? 0 : _current + _last.Count();
    }

    internal bool IsFull()
    {
        return NextStart() == _numEntries;
    }

    internal IovArray Next()
    {
        _current = NextStart();
        _last = new IovArray(_cleanable.Memory.Slice(_current * IovArray.IOV_SIZE,
                (_numEntries - _current) * IovArray.IOV_SIZE));
        return _last;
    }

    internal void Clear()
    {
        _current = 0;
        _last = null;
    }

    internal void Release()
    {
        _cleanable.Dispose();
    }
}
