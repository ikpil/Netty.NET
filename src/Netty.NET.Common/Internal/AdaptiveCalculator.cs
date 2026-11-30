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
using System.Collections.Generic;
using System.Globalization;
using static Netty.NET.Common.Internal.ObjectUtil;

namespace Netty.NET.Common.Internal;

/**
 * Calculate sizes in a adaptive way.
 */
public sealed class AdaptiveCalculator
{
    private const int INDEX_INCREMENT = 4;
    private const int INDEX_DECREMENT = 1;

    private static readonly int[] SIZE_TABLE;

    static AdaptiveCalculator()
    {
        List<int> sizeTable = new List<int>();

        for (int i = 16; i < 512; i += 16)
        {
            sizeTable.Add(i);
        }

        // Suppress a warning since i becomes negative when an integer overflow happens
        for (int i = 512; i > 0; i <<= 1)
        {
            sizeTable.Add(i);
        }

        SIZE_TABLE = new int[sizeTable.Count];

        for (int i = 0; i < SIZE_TABLE.Length; i ++)
        {
            SIZE_TABLE[i] = sizeTable[i];
        }
    }

    private static int GetSizeTableIndex(int size)
    {
        for (int low = 0, high = SIZE_TABLE.Length - 1;;)
        {
            if (high < low)
            {
                return low;
            }
            if (high == low)
            {
                return high;
            }

            int mid = low + high >>> 1;
            int a = SIZE_TABLE[mid];
            int b = SIZE_TABLE[mid + 1];
            if (size > b)
            {
                low = mid + 1;
            }
            else if (size < a)
            {
                high = mid - 1;
            }
            else if (size == a)
            {
                return mid;
            }
            else
            {
                return mid + 1;
            }
        }
    }

    private readonly int minIndex;
    private readonly int maxIndex;
    private readonly int minCapacity;
    private readonly int maxCapacity;
    private int index;
    private int _nextSize;
    private bool decreaseNow;

    // CLR: as in the source, a minimum, initial or maximum below the first 16-byte bucket leaves index -1 and
    // fails with IndexOutOfRangeException (ArrayIndexOutOfBoundsException), and bounds that do not straddle a
    // bucket may yield sizes outside [minimum, maximum].
    public AdaptiveCalculator(int minimum, int initial, int maximum)
    {
        CheckPositive(minimum, "minimum");
        if (initial < minimum)
        {
            throw new ArgumentException("initial: " + initial.ToString(CultureInfo.InvariantCulture));
        }
        if (maximum < initial)
        {
            throw new ArgumentException("maximum: " + maximum.ToString(CultureInfo.InvariantCulture));
        }

        int minIndex = GetSizeTableIndex(minimum);
        if (SIZE_TABLE[minIndex] < minimum)
        {
            this.minIndex = Math.Min(minIndex + 1, SIZE_TABLE.Length - 1);
        }
        else
        {
            this.minIndex = minIndex;
        }

        int maxIndex = GetSizeTableIndex(maximum);
        if (SIZE_TABLE[maxIndex] > maximum)
        {
            this.maxIndex = Math.Max(maxIndex - 1, 0);
        }
        else
        {
            this.maxIndex = maxIndex;
        }

        int initialIndex = GetSizeTableIndex(initial);
        if (SIZE_TABLE[initialIndex] > initial)
        {
            this.index = Math.Max(initialIndex - 1, 0);
        }
        else
        {
            this.index = initialIndex;
        }

        this.minCapacity = minimum;
        this.maxCapacity = maximum;
        _nextSize = Math.Clamp(SIZE_TABLE[index], minCapacity, maxCapacity);
    }

    public void Record(int size)
    {
        if (size <= SIZE_TABLE[Math.Max(0, index - INDEX_DECREMENT)])
        {
            if (decreaseNow)
            {
                index = Math.Max(index - INDEX_DECREMENT, minIndex);
                _nextSize = Math.Clamp(SIZE_TABLE[index], minCapacity, maxCapacity);
                decreaseNow = false;
            }
            else
            {
                decreaseNow = true;
            }
        }
        else if (size >= _nextSize)
        {
            index = Math.Min(index + INDEX_INCREMENT, maxIndex);
            _nextSize = Math.Clamp(SIZE_TABLE[index], minCapacity, maxCapacity);
            decreaseNow = false;
        }
    }

    public int NextSize()
    {
        return _nextSize;
    }
}
