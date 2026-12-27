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
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.IoUringRefCntZeroAwaiter;

namespace Netty.NET.Transport.Tests;

public class IoUringDatagramWriteLifecycleTest
{
    [Fact(Timeout = 30000)]
    public async Task TestCloseKeepsSendmsgDatagramAliveUntilTerminalCqe()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        IChannel channel = null;
        try
        {
            channel = await new Bootstrap().Group(group)
                    .ChannelFactory(() => new IoUringDatagramChannel(SocketProtocolFamily.Inet))
                    .Handler(new ChannelInboundHandlerAdapter()).BindAsync(NetUtil.LOCALHOST4, 0, token);

            ByteBuf buffer = null;
            int refCntAfterClose = -1;
            var closeIssued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.EventLoop().Execute(() =>
            {
                buffer = channel.Alloc().DirectBuffer(1024);
                buffer.WriteZero(buffer.Capacity());
                _ = channel.WriteAndFlushAsync(new DatagramPacket(buffer, new IPEndPoint(NetUtil.LOCALHOST4, 9)), token);

                // CQEs cannot be reaped until this event-loop task returns.
                _ = channel.CloseAsync(token);
                refCntAfterClose = buffer.RefCnt();
                closeIssued.SetResult();
            });

            var timeout = TimeSpan.FromSeconds(5);
            await closeIssued.Task.WaitAsync(timeout, token);
            Assert.NotNull(buffer);
            Assert.Equal(1, refCntAfterClose);

            await channel.CloseFuture().WaitAsync(timeout, token);
            Assert.True(await AwaitRefCntZero(channel, buffer, timeout),
                    "sendmsg memory was not released by its terminal CQE");
        }
        finally
        {
            if (channel != null)
            {
                await channel.CloseAsync(CancellationToken.None);
            }

            await group.ShutdownGracefullyAsync();
        }
    }
}
