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

using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class PendingZeroCopyWritesTest
{
    [Fact]
    public void AdoptsReferencesAndReleasesNotificationsOutOfOrder()
    {
        PendingZeroCopyWrites pending = new PendingZeroCopyWrites();
        ByteBuf first = Unpooled.Buffer(1).WriteByte(1);
        ByteBuf second = Unpooled.Buffer(1).WriteByte(2);
        long firstId = pending.NextUserData();
        long secondId = pending.NextUserData();

        try
        {
            PendingZeroCopyWrites.PendingWrite firstWrite = pending.Register(firstId);
            firstWrite.Add(first.Retain());
            PendingZeroCopyWrites.PendingWrite secondWrite = pending.Register(secondId);
            secondWrite.Add(second.Retain());
            Assert.Equal(2, first.RefCnt());
            Assert.Equal(2, second.RefCnt());

            pending.Release(secondId);
            Assert.Equal(2, first.RefCnt());
            Assert.Equal(1, second.RefCnt());

            long reusedId = pending.NextUserData();
            Assert.Equal(secondId, reusedId);
            PendingZeroCopyWrites.PendingWrite reusedWrite = pending.Register(reusedId);
            Assert.Same(secondWrite, reusedWrite);
            reusedWrite.Add(second.Retain());
            pending.Release(reusedId);
            Assert.Equal(1, second.RefCnt());

            pending.Release(firstId);
            Assert.Equal(1, first.RefCnt());
        }
        finally
        {
            if (first.RefCnt() == 2)
            {
                pending.Release(firstId);
            }

            if (second.RefCnt() == 2)
            {
                pending.Release(secondId);
            }

            first.Release();
            second.Release();
        }
    }

    [Fact]
    public void EmptySlotsRemainReservedUntilCompletion()
    {
        PendingZeroCopyWrites pending = new PendingZeroCopyWrites();
        long firstId = pending.NextUserData();
        long secondId = pending.NextUserData();
        Assert.Equal(1L, firstId);
        Assert.Equal(2L, secondId);

        pending.Register(firstId);
        pending.Recycle(secondId);
        Assert.Equal(secondId, pending.NextUserData());
        Assert.Equal(3L, pending.NextUserData());

        pending.Release(firstId);
        Assert.Equal(firstId, pending.NextUserData());
    }

    [Fact]
    public void OverflowDoesNotPreventPooledIdReuse()
    {
        PendingZeroCopyWrites pending = new PendingZeroCopyWrites();

        for (int id = 1; id <= short.MaxValue; id++)
        {
            Assert.Equal(id, pending.NextUserData());
        }

        long overflowId = pending.NextUserData();
        Assert.Equal(short.MaxValue + 1L, overflowId);
        ByteBuf buffer = Unpooled.Buffer(1).WriteByte(1);
        pending.Register(overflowId).Add(buffer.Retain());

        try
        {
            pending.Recycle(1);
            Assert.Equal(1L, pending.NextUserData());
            Assert.Equal(2, buffer.RefCnt());

            for (int id = 1; id <= short.MaxValue; id++)
            {
                pending.Recycle(id);
            }

            Assert.Equal(2, buffer.RefCnt());
            pending.Release(overflowId);
            Assert.Equal(1, buffer.RefCnt());
        }
        finally
        {
            if (buffer.RefCnt() == 2)
            {
                pending.Release(overflowId);
            }

            buffer.Release();
        }
    }
}
