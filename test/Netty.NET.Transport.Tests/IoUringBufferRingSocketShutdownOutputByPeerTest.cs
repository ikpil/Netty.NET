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

using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

public class IoUringBufferRingSocketShutdownOutputByPeerTest : SocketShutdownOutputByPeerSourceTest
{
    protected override List<IBootstrapFactory<ServerBootstrap>> NewFactories()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsRegisterBufferRingSupported(), "Buffer rings unavailable.");
        return IoUringSocketTestPermutation.INSTANCE.ServerSocket();
    }

    protected override void Configure(ServerBootstrap sb, IByteBufAllocator allocator)
    {
        base.Configure(sb, allocator);
        sb.ChildOption(IoUringChannelOption.IO_URING_BUFFER_GROUP_ID, IoUringSocketTestPermutation.BGID);
    }
}
