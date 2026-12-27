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
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IovBufferCollectorTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public async Task RetainsOnlyBuffersAddedToIovArray()
    {
        LoadJNI();
        var iovArray = new IovArray(3);
        iovArray.MaxCount(2);
        await AssertRetainedBuffers(iovArray, 2,
                Unpooled.DirectBuffer(1).WriteByte(1),
                Unpooled.DirectBuffer(1).WriteByte(2),
                Unpooled.DirectBuffer(1).WriteByte(3));
    }

    [Fact]
    public async Task RetainsPartiallyAddedCompositeBuffer()
    {
        LoadJNI();
        var composite = Unpooled.CompositeBuffer(2);
        composite.AddComponents(new[] { Unpooled.DirectBuffer(1).WriteByte(2), Unpooled.DirectBuffer(1).WriteByte(3) }, true);

        // The first message leaves room for only one component of the composite.
        await AssertRetainedBuffers(new IovArray(2), 2,
                Unpooled.DirectBuffer(1).WriteByte(1), composite, Unpooled.DirectBuffer(1).WriteByte(4));
    }

    [Fact]
    public async Task RetainsFirstBufferExceedingMaxBytes()
    {
        LoadJNI();
        var iovArray = new IovArray(2);
        iovArray.MaxBytes(1);
        await AssertRetainedBuffers(iovArray, 1,
                Unpooled.DirectBuffer(2).WriteShort(1), Unpooled.DirectBuffer(1).WriteByte(2));
    }

    private static async Task AssertRetainedBuffers(IovArray iovArray, int expectedCount, params ByteBuf[] messages)
    {
        var channel = new EmbeddedChannel();
        IReadOnlyList<IReferenceCounted> retained = Array.Empty<IReferenceCounted>();
        try
        {
            ChannelOutboundBuffer outbound = channel.OutboundBuffer();
            foreach (ByteBuf message in messages)
            {
                _ = outbound.AddMessage(message, message.ReadableBytes());
            }

            outbound.AddFlush();
            outbound.ForEachFlushedMessage(iovArray);
            retained = new AbstractIoUringStreamChannel.IovBufferCollector().Collect(outbound, iovArray.Count());
            Assert.Equal(expectedCount, retained.Count);
            for (int i = 0; i < expectedCount; i++)
            {
                Assert.Same(messages[i], retained[i]);
            }

            // Discard the outbound queue. Only submitted messages should remain alive.
            await channel.CloseAsync();
            for (int i = 0; i < messages.Length; i++)
            {
                Assert.Equal(i < expectedCount ? 1 : 0, messages[i].RefCnt());
            }
        }
        finally
        {
            channel.FinishAndReleaseAll();
            foreach (IReferenceCounted buffer in retained)
            {
                buffer.Release();
            }

            iovArray.Release();
        }
    }
}
