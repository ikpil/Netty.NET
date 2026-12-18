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

namespace Netty.NET.Transport.Channels.Uring;

internal static class UserData
{
    //  63             32 31      24 23      16 15       0
    // [     id        ][ unused ][   op    ][   data    ]
    internal static long Encode(int id, byte op, short data)
    {
        return ((long)id << 32) | ((op & 0xFFL) << 16) | (data & 0xFFFFL);
    }

    internal static int DecodeId(long udata)
    {
        return unchecked((int)(udata >>> 32));
    }

    internal static byte DecodeOp(long udata)
    {
        return unchecked((byte)(udata >>> 16));
    }

    internal static short DecodeData(long udata)
    {
        return unchecked((short)udata);
    }
}
