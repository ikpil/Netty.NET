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
using System.Collections.Generic;
using System;
using System.ComponentModel;
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

public class IoUringBufferRingSocketRstTest : SocketRstSourceTest
{
    protected override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsRegisterBufferRingSupported(), "Buffer rings unavailable.");
        return IoUringSocketTestPermutation.INSTANCE.Socket();
    }

    protected override void Configure(ServerBootstrap sb, Bootstrap cb, IByteBufAllocator allocator)
    {
        base.Configure(sb, cb, allocator);
        sb.ChildOption(IoUringChannelOption.IO_URING_BUFFER_GROUP_ID, IoUringSocketTestPermutation.BGID);
        cb.Option(IoUringChannelOption.IO_URING_BUFFER_GROUP_ID, IoUringSocketTestPermutation.BGID);
    }

    protected override void AssertRstOnCloseException(Exception cause, IChannel clientChannel)
    {
        if (clientChannel is not AbstractIoUringChannel)
        {
            base.AssertRstOnCloseException(cause, clientChannel);
            return;
        }

        const int ECONNRESET = 104;
        IOException error = Assert.IsType<IOException>(cause);
        Assert.Equal(ECONNRESET, Assert.IsType<Win32Exception>(error.InnerException).NativeErrorCode);
    }
}
