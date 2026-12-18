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

using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class PendingOpMapTest
{
    [Fact]
    public void TestRegisterAndFind()
    {
        PendingOpMap map = new PendingOpMap(4);
        long token = map.NextToken();

        map.RegisterNormal(token, 42, (byte)7, long.MaxValue);

        int slot = map.FindSlot(token);
        Assert.True(slot >= 0);
        Assert.Equal(42, map.RegistrationId(slot));
        Assert.Equal((byte)7, map.Op(slot));
        Assert.Equal(long.MaxValue, map.UserData(slot));
        Assert.Equal(3, PendingOpMap.TokenSequence(token));
    }

    [Fact]
    public void TestExpandPreservesEntries()
    {
        PendingOpMap map = new PendingOpMap(2);
        long[] tokens = new long[32];

        for (int i = 0; i < tokens.Length; i++)
        {
            long token = map.NextToken();
            tokens[i] = token;
            map.RegisterNormal(token, i + 1, (byte)i, i * 100L);
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            int slot = map.FindSlot(tokens[i]);
            Assert.True(slot >= 0);
            Assert.Equal(i + 1, map.RegistrationId(slot));
            Assert.Equal((byte)i, map.Op(slot));
            Assert.Equal(i * 100L, map.UserData(slot));
        }
    }

    [Fact]
    public void TestReleaseSkipsTombstonesOnRehash()
    {
        PendingOpMap map = new PendingOpMap(8);
        long first = Register(map, 1);
        long second = Register(map, 2);
        long third = Register(map, 3);
        long live = Register(map, 4);

        // The third release leaves one live entry and three tombstones, which triggers rehash.
        map.Release(map.FindSlot(first));
        map.Release(map.FindSlot(second));
        map.Release(map.FindSlot(third));

        Assert.Equal(-1, map.FindSlot(first));
        Assert.Equal(-1, map.FindSlot(second));
        Assert.Equal(-1, map.FindSlot(third));

        int slot = map.FindSlot(live);
        Assert.True(slot >= 0);
        Assert.Equal(4, map.RegistrationId(slot));
        Assert.Equal((byte)4, map.Op(slot));
        Assert.Equal(4L, map.UserData(slot));
    }

    [Fact]
    public void TestRegisterAfterRelease()
    {
        PendingOpMap map = new PendingOpMap(4);
        long released = Register(map, 1);
        long live = Register(map, 2);

        map.Release(map.FindSlot(released));
        long next = Register(map, 3);

        Assert.Equal(-1, map.FindSlot(released));

        int liveSlot = map.FindSlot(live);
        Assert.True(liveSlot >= 0);
        Assert.Equal(2, map.RegistrationId(liveSlot));

        int nextSlot = map.FindSlot(next);
        Assert.True(nextSlot >= 0);
        Assert.Equal(3, map.RegistrationId(nextSlot));
        Assert.Equal((byte)3, map.Op(nextSlot));
        Assert.Equal(3L, map.UserData(nextSlot));
    }

    private static long Register(PendingOpMap map, int value)
    {
        long token = map.NextToken();
        map.RegisterNormal(token, value, (byte)value, value);
        return token;
    }
}
