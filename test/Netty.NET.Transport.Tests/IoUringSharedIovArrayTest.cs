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

public class IoUringSharedIovArrayTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public void EachWriteMayUseIovMax()
    {
        LoadJNI();
        var shared = new IoUringSharedIovArray(2 * IovArray.IOV_MAX);
        ByteBuf buf = Unpooled.DirectBuffer().WriteZero(1);
        try
        {
            IovArray first = shared.Next();
            for (int i = 0; i < IovArray.IOV_MAX; i++)
            {
                Assert.True(first.Add(buf, 0, 1));
            }

            Assert.False(first.Add(buf, 0, 1));
            Assert.False(shared.IsFull());

            IovArray second = shared.Next();
            Assert.Equal(0, second.Count());
            for (int i = 0; i < IovArray.IOV_MAX; i++)
            {
                Assert.True(second.Add(buf, 0, 1));
            }

            Assert.Equal(first.MemoryAddress(IovArray.IOV_MAX), second.MemoryAddress(0));
            Assert.True(shared.IsFull());
        }
        finally
        {
            buf.Release();
            shared.Release();
        }
    }

    [Fact]
    public void NextWriteStartsAfterThePreviousOne()
    {
        LoadJNI();
        var shared = new IoUringSharedIovArray(64);
        ByteBuf buf = Unpooled.DirectBuffer().WriteZero(1);
        try
        {
            IovArray first = shared.Next();
            Assert.True(first.Add(buf, 0, 1));
            Assert.True(first.Add(buf, 0, 1));

            IovArray second = shared.Next();
            Assert.Equal(0, second.Count());
            Assert.Equal(first.MemoryAddress(2), second.MemoryAddress(0));
        }
        finally
        {
            buf.Release();
            shared.Release();
        }
    }

    [Fact]
    public void EmptyWriteReusesItsIovArray()
    {
        LoadJNI();
        var shared = new IoUringSharedIovArray(64);
        try
        {
            IovArray first = shared.Next();
            Assert.Equal(first.MemoryAddress(0), shared.Next().MemoryAddress(0));
        }
        finally
        {
            shared.Release();
        }
    }

    [Fact]
    public void ClearReusesAllEntries()
    {
        LoadJNI();
        var shared = new IoUringSharedIovArray(64);
        ByteBuf buf = Unpooled.DirectBuffer().WriteZero(1);
        try
        {
            IovArray first = shared.Next();
            Assert.True(first.Add(buf, 0, 1));
            IovArray second = shared.Next();
            Assert.True(second.Add(buf, 0, 1));

            shared.Clear();
            Assert.Equal(first.MemoryAddress(0), shared.Next().MemoryAddress(0));
        }
        finally
        {
            buf.Release();
            shared.Release();
        }
    }
}
