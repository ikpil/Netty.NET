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

using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class DatagramRecvMsgSourceTest : AbstractDatagramTest
{
    [Fact(Timeout = 8_000)]
    public Task TestRecvMsgDontBlock()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        return Run(TestContext.Current, (sb, cb) => TestRecvMsgDontBlock0(sb, cb, cancellationToken));
    }

    private async Task TestRecvMsgDontBlock0(Bootstrap sb, Bootstrap cb, CancellationToken cancellationToken)
    {
        IChannel server = null;
        IChannel client = null;

        try
        {
            client = await cb.Handler(new ChannelInboundHandlerAdapter())
                .BindAsync(NewSocketAddress(), cancellationToken);

            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readComplete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server = await sb.Handler(new RecvMsgHandler(read, readComplete))
                .Option(ChannelOption.RECVBUF_ALLOCATOR, new FixedRecvByteBufAllocator(2048))
                .BindAsync(NewSocketAddress(), cancellationToken);

            var address = (IPEndPoint)server.LocalAddress();
            var packet = new DatagramPacket(client.Alloc().Buffer().WriteZero(512), address);
            await client.WriteAndFlushAsync(packet, cancellationToken);
            await read.Task.WaitAsync(cancellationToken);
            await readComplete.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            if (client != null)
            {
                await client.CloseAsync(CancellationToken.None);
            }

            if (server != null)
            {
                await server.CloseAsync(CancellationToken.None);
            }
        }
    }

    private sealed class RecvMsgHandler(TaskCompletionSource read, TaskCompletionSource readComplete)
        : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            read.TrySetResult();
            ReferenceCountUtil.Release(msg);
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            readComplete.TrySetResult();
        }
    }
}
