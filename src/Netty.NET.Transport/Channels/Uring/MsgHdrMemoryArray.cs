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
using System.Diagnostics;
using Netty.NET.Common;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class MsgHdrMemoryArray
{
    internal const long NO_ID = 0;

    private readonly MsgHdrMemory[] _hdrs;
    private readonly int _capacity;
    private readonly long[] _ids;
    private readonly NativeMemoryOwner _msgHdrMemoryArrayMemoryCleanable;
    private bool _released;
    private int _idx;

    internal MsgHdrMemoryArray(short capacity)
    {
        Debug.Assert(capacity >= 0);
        _capacity = capacity;
        _hdrs = new MsgHdrMemory[capacity];
        _ids = new long[capacity];
        int total = MsgHdrMemory.MSG_HDR_SIZE * capacity;
        _msgHdrMemoryArrayMemoryCleanable = NativeMemoryAllocator.Shared.Allocate(total, clear: true);

        try
        {
            Memory<byte> memory = _msgHdrMemoryArrayMemoryCleanable.Memory;
            for (int i = 0; i < _hdrs.Length; i++)
            {
                _hdrs[i] = new MsgHdrMemory((short)i, memory);
                _ids[i] = NO_ID;
            }
        }
        catch
        {
            _msgHdrMemoryArrayMemoryCleanable.Dispose();
            throw;
        }
    }

    internal bool IsFull()
    {
        return _idx == _hdrs.Length;
    }

    internal MsgHdrMemory NextHdr()
    {
        if (IsFull())
        {
            return null;
        }

        return _hdrs[_idx++];
    }

    internal void RestoreNextHdr(MsgHdrMemory hdr)
    {
        Debug.Assert(hdr.Idx() == _idx - 1);
        _idx--;
    }

    internal MsgHdrMemory Hdr(int idx)
    {
        return _hdrs[idx];
    }

    internal long Id(int idx)
    {
        return _ids[idx];
    }

    internal void SetId(int idx, long id)
    {
        _ids[idx] = id;
    }

    internal void Clear()
    {
        Array.Fill(_ids, NO_ID, 0, _idx);
        _idx = 0;
    }

    internal int Length()
    {
        return _idx;
    }

    internal void Release()
    {
        Debug.Assert(!_released);
        _released = true;

        for (int i = 0; i < _hdrs.Length; i++)
        {
            MsgHdrMemory hdr = _hdrs[i];
            hdr.Release();
            _hdrs[i] = null;
        }

        _msgHdrMemoryArrayMemoryCleanable.Dispose();
    }

    internal int Capacity()
    {
        return _capacity;
    }
}
