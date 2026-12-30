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
using System.Collections.Generic;
using Netty.NET.Common;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class PendingZeroCopyWrites
{
    private const int MAX_POOLED_ID = short.MaxValue;

    private PendingWrite[] _pooled;
    private short[] _freeIdStack;
    private int _freeStackTop;
    private long _nextOverflowId = MAX_POOLED_ID + 1L;
    private Dictionary<long, PendingWrite> _overflow;

    internal PendingZeroCopyWrites()
    {
        _pooled = new PendingWrite[4];
        _freeIdStack = new short[_pooled.Length];
        // Slot zero is unused.
        for (int id = _pooled.Length - 1; id > 0; id--)
        {
            _freeIdStack[_freeStackTop++] = (short)id;
        }
    }

    internal long NextUserData()
    {
        if (_freeStackTop > 0)
        {
            return _freeIdStack[--_freeStackTop];
        }

        return NextUserDataSlow();
    }

    private long NextUserDataSlow()
    {
        int oldCapacity = _pooled.Length;
        if (oldCapacity == MAX_POOLED_ID + 1)
        {
            return _nextOverflowId++;
        }

        int newCapacity = oldCapacity << 1;
        Array.Resize(ref _pooled, newCapacity);
        _freeIdStack = new short[newCapacity];
        for (int id = newCapacity - 1; id >= oldCapacity; id--)
        {
            _freeIdStack[_freeStackTop++] = (short)id;
        }

        return NextUserData();
    }

    internal PendingWrite Register(long userData)
    {
        if (userData > MAX_POOLED_ID)
        {
            return RegisterOverflow(userData);
        }

        return _pooled[(int)userData] ??= new PendingWrite();
    }

    private PendingWrite RegisterOverflow(long userData)
    {
        _overflow ??= new Dictionary<long, PendingWrite>(2);
        var write = new PendingWrite();
        _overflow[userData] = write;
        return write;
    }

    internal void Release(long userData)
    {
        PendingWrite write;
        if (userData <= MAX_POOLED_ID)
        {
            write = _pooled[(int)userData];
        }
        else
        {
            _overflow.Remove(userData, out write);
        }

        write.Release();
        Recycle(userData);
    }

    internal void Recycle(long userData)
    {
        if (userData <= MAX_POOLED_ID)
        {
            _freeIdStack[_freeStackTop++] = (short)userData;
        }
    }

    internal sealed class PendingWrite
    {
        private IReferenceCounted[] _references = new IReferenceCounted[1];
        private int _count;

        internal void Add(IReferenceCounted reference)
        {
            if (_count == _references.Length)
            {
                Array.Resize(ref _references, _count << 1);
            }

            _references[_count++] = reference;
        }

        internal void Release()
        {
            for (int i = 0; i < _count; i++)
            {
                ReferenceCountUtil.SafeRelease(_references[i]);
                _references[i] = null;
            }

            _count = 0;
        }
    }
}
