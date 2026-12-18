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

public class MsgHdrMemoryArrayTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public void ReleaseNullsHdrEntriesToAllowGarbageCollection()
    {
        LoadJNI();

        const short capacity = 4;
        var array = new MsgHdrMemoryArray(capacity);
        for (int i = 0; i < capacity; i++)
        {
            Assert.NotNull(array.Hdr(i));
        }

        array.Release();

        for (int i = 0; i < capacity; i++)
        {
            Assert.Null(array.Hdr(i));
        }
    }
}
