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
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringFileRegionTest
{
    [Fact]
    public async Task TestSendFile()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        const string sampleString = "hello netty io_uring sendFile!";
        string file = Path.GetTempFileName();
        IChannel server = null;
        IChannel client = null;
        try
        {
            File.WriteAllText(file, sampleString, Encoding.ASCII);
            var input = new FileInfo(file);
            var handler = new FileHandler(input.Length);
            server = await new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()
                    .ChildHandler(handler).BindAsync(NetUtil.LOCALHOST, 0, token);
            client = await new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(server.LocalAddress(), token);

            await client.WriteAndFlushAsync(new DefaultFileRegion(input, 0, input.Length), token);
            ByteBuf result = await handler.SendFileResult.Task.WaitAsync(token);
            ByteBuf expected = Unpooled.CopiedBuffer(sampleString, Encoding.ASCII);
            try
            {
                Assert.Equal(expected, result);
            }
            finally
            {
                result.Release();
                expected.Release();
            }
        }
        finally
        {
            if (server != null)
            {
                await server.CloseAsync(CancellationToken.None);
            }

            if (client != null)
            {
                await client.CloseAsync(CancellationToken.None);
            }

            await group.ShutdownGracefullyAsync();
            File.Delete(file);
        }
    }

    private sealed class FileHandler(long length) : ChannelInboundHandlerAdapter
    {
        internal readonly TaskCompletionSource<ByteBuf> SendFileResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CompositeByteBuf _compositeByteBuf;

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            _compositeByteBuf = ctx.Alloc().CompositeBuffer();
        }

        public override void HandlerRemoved(IChannelHandlerContext ctx)
        {
            _compositeByteBuf?.Release();
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            _compositeByteBuf.AddComponent((ByteBuf)msg, true);
            if (_compositeByteBuf.ReadableBytes() == length)
            {
                SendFileResult.SetResult(_compositeByteBuf);
                _compositeByteBuf = null;
            }
        }
    }
}
