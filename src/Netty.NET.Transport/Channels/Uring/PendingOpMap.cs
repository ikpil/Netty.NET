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
using System.Numerics;
using System.Threading;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class PendingOpMap
{
    private const float LOAD_FACTOR = 0.5f;
    // Fibonacci hashing spreads the monotonically increasing token sequence across the table.
    private const long HASH_MULTIPLIER = unchecked((long)0x9E3779B97F4A7C15UL);
    private const long EMPTY = 0;
    private const long TOMBSTONE = 1;

    private long[] _tokens;
    private int[] _registrationIds;
    private byte[] _ops;
    private long[] _userDatas;
    private int _mask;
    private int _maxSize;
    private int _size;
    private int _tombstones;
    private long _nextSequence = 3;

    internal PendingOpMap(int initialCapacity)
    {
        _tokens = new long[initialCapacity];
        _registrationIds = new int[initialCapacity];
        _ops = new byte[initialCapacity];
        _userDatas = new long[initialCapacity];
        _mask = initialCapacity - 1;
        _maxSize = CalcMaxSize(initialCapacity);
    }

    internal long NextToken()
    {
        long sequence = unchecked(Interlocked.Increment(ref _nextSequence) - 1);
        if (sequence <= 0)
        {
            // Monotonic sequence starting at 3, about 29k years at 10M/s before overflow.
            throw new InvalidOperationException("slow path sequence overflow");
        }

        return Token(sequence);
    }

    internal void RegisterNormal(long token, int registrationId, byte op, long userData)
    {
        for (;;)
        {
            int startIndex = HashIndex(token, _mask);
            int index = startIndex;
            int firstTombstone = -1;

            for (;;)
            {
                long existing = _tokens[index];
                if (existing == EMPTY)
                {
                    InsertAt(firstTombstone == -1 ? index : firstTombstone, token, registrationId, op, userData);
                    return;
                }

                if (existing == TOMBSTONE && firstTombstone == -1)
                {
                    firstTombstone = index;
                }

                if ((index = ProbeNext(index)) == startIndex)
                {
                    Rehash(ExpandCapacity(_tokens.Length));
                    break;
                }
            }
        }
    }

    internal int FindSlot(long token)
    {
        int startIndex = HashIndex(token, _mask);
        int index = startIndex;

        for (;;)
        {
            long existing = _tokens[index];
            if (existing == EMPTY)
            {
                return -1;
            }

            if (existing == token)
            {
                return index;
            }

            if ((index = ProbeNext(index)) == startIndex)
            {
                return -1;
            }
        }
    }

    internal int RegistrationId(int slot)
    {
        return _registrationIds[slot];
    }

    internal byte Op(int slot)
    {
        return _ops[slot];
    }

    internal long UserData(int slot)
    {
        return _userDatas[slot];
    }

    internal void Release(int slot)
    {
        // Only tokens define slot liveness. Payloads are overwritten on reuse or discarded on rehash.
        _tokens[slot] = TOMBSTONE;
        _size--;
        _tombstones++;

        if (_size != 0 && _tombstones > _size)
        {
            Rehash(_tokens.Length);
        }
    }

    private void InsertAt(int index, long token, int registrationId, byte op, long userData)
    {
        if (_tokens[index] == TOMBSTONE)
        {
            _tombstones--;
        }

        _tokens[index] = token;
        _registrationIds[index] = registrationId;
        _ops[index] = op;
        _userDatas[index] = userData;
        _size++;

        if (_size + _tombstones > _maxSize)
        {
            Rehash(_size > _maxSize ? ExpandCapacity(_tokens.Length) : _tokens.Length);
        }
    }

    private void Rehash(int newCapacity)
    {
        long[] oldTokens = _tokens;
        int[] oldRegistrationIds = _registrationIds;
        byte[] oldOps = _ops;
        long[] oldUserDatas = _userDatas;

        _tokens = new long[newCapacity];
        _registrationIds = new int[newCapacity];
        _ops = new byte[newCapacity];
        _userDatas = new long[newCapacity];
        _mask = newCapacity - 1;
        _maxSize = CalcMaxSize(newCapacity);
        _size = 0;
        _tombstones = 0;

        for (int i = 0; i < oldTokens.Length; i++)
        {
            long token = oldTokens[i];
            // Only move live tokens to the new array.
            if (token < 0)
            {
                InsertDuringRehash(token, oldRegistrationIds[i], oldOps[i], oldUserDatas[i]);
            }
        }
    }

    private void InsertDuringRehash(long token, int registrationId, byte op, long userData)
    {
        int index = HashIndex(token, _mask);

        for (;;)
        {
            if (_tokens[index] == EMPTY)
            {
                _tokens[index] = token;
                _registrationIds[index] = registrationId;
                _ops[index] = op;
                _userDatas[index] = userData;
                _size++;
                return;
            }

            index = ProbeNext(index);
        }
    }

    // Bit 63 distinguishes slow-path and internal tokens from packed fast-path user data.
    internal static long Token(long sequence)
    {
        return long.MinValue | sequence;
    }

    internal static long TokenSequence(long token)
    {
        return token & long.MaxValue;
    }

    private static int HashIndex(long key, int mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        return (int)(unchecked(key * HASH_MULTIPLIER) >>> BitOperations.LeadingZeroCount((ulong)mask));
    }

    private int ProbeNext(int index)
    {
        return index + 1 & _mask;
    }

    private static int CalcMaxSize(int capacity)
    {
        return Math.Min(capacity - 1, (int)(capacity * LOAD_FACTOR));
    }

    private static int ExpandCapacity(int capacity)
    {
        int newCapacity = capacity << 1;
        if (newCapacity <= 0)
        {
            throw new InvalidOperationException("slow path table overflow");
        }

        return newCapacity;
    }
}
