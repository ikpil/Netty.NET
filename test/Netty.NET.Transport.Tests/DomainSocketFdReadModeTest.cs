/*
 * Copyright 2025 The Netty Project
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
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class DomainSocketFdReadModeTest : AbstractDomainSocketFdTest
{
    private const string Expected = "Hello World";

    [Fact(Timeout = 30000)]
    public async Task TestSendRecvFd()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, (sb, cb) => TestSendRecvFd0(sb, cb, token));
    }

    protected virtual (AbstractChannel Channel, SafeSocketHandle Descriptor) NewDescriptorChannel()
    {
        var channel = new NioDomainSocketChannel();
        return (channel, channel.Fd());
    }

    private async Task TestSendRecvFd0(ServerBootstrap sb, Bootstrap cb, CancellationToken token)
    {
        var recvFdFuture = new TaskCompletionSource<SafeFileHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recvByteBufFuture = new TaskCompletionSource<ByteBuf>(TaskCreationOptions.RunContinuationsAsynchronously);
        sb.ChildHandler(new ServerHandler(this, recvFdFuture, recvByteBufFuture));
        cb.Handler(new ClientHandler(recvFdFuture, recvByteBufFuture));
        cb.Option(ChannelOption.DOMAIN_SOCKET_READ_MODE, DomainSocketReadMode.FILE_DESCRIPTORS);

        IChannel sc = await sb.BindAsync(token);
        IChannel cc = null;
        ByteBuf recvBuffer = null;

        try
        {
            cc = await cb.ConnectAsync(sc.LocalAddress(), token);
            using SafeFileHandle fd = await recvFdFuture.Task.WaitAsync(token);
            Assert.False(fd.IsClosed);
            Assert.NotEqual(IntPtr.Zero, fd.DangerousGetHandle());
            fd.Close();
            Assert.True(fd.IsClosed);

            recvBuffer = await recvByteBufFuture.Task.WaitAsync(token);
            Assert.Equal(Expected, recvBuffer.ToString(Encoding.Default));
        }
        finally
        {
            recvBuffer?.Release();
            await Task.WhenAll(cc?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                sc.CloseAsync(CancellationToken.None));
        }
    }

    private sealed class ServerHandler(DomainSocketFdReadModeTest test, TaskCompletionSource<SafeFileHandle> recvFdFuture,
        TaskCompletionSource<ByteBuf> recvByteBufFuture) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            _ = SendFd(ctx);
        }

        private async Task SendFd(IChannelHandlerContext ctx)
        {
            var (ch, descriptor) = test.NewDescriptorChannel();

            try
            {
                await ctx.WriteAndFlushAsync(descriptor, CancellationToken.None);
            }
            catch (Exception cause)
            {
                recvFdFuture.TrySetException(cause);
                return;
            }
            finally
            {
                ch.CloseForcibly();
            }

            try
            {
                ByteBuf sendBuffer = ctx.Alloc().DirectBuffer(Expected.Length);
                sendBuffer.WriteBytes(Encoding.Default.GetBytes(Expected));
                await ctx.WriteAndFlushAsync(sendBuffer, CancellationToken.None);
            }
            catch (Exception cause)
            {
                recvByteBufFuture.TrySetException(cause);
            }
        }
    }

    private sealed class ClientHandler(TaskCompletionSource<SafeFileHandle> recvFdFuture,
        TaskCompletionSource<ByteBuf> recvByteBufFuture) : ChannelInboundHandlerAdapter
    {
        private CompositeByteBuf _byteBufs;

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            if (msg is SafeFileHandle fd)
            {
                recvFdFuture.TrySetResult(fd);
                ctx.Channel().Config().SetOption(ChannelOption.DOMAIN_SOCKET_READ_MODE, DomainSocketReadMode.BYTES);
            }
            else
            {
                _byteBufs.AddComponent((ByteBuf)msg, true);
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            ctx.Channel().Config().TryGetOption(ChannelOption.DOMAIN_SOCKET_READ_MODE, out var mode);
            if (mode == DomainSocketReadMode.FILE_DESCRIPTORS)
            {
                recvFdFuture.TrySetException(cause);
            }
            else
            {
                recvByteBufFuture.TrySetException(cause);
            }

            _ = ctx.CloseAsync();
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            if (_byteBufs != null)
            {
                if (!recvByteBufFuture.TrySetResult(_byteBufs))
                {
                    _byteBufs.Release();
                }

                _byteBufs = null;
            }
            else
            {
                // After receiving the file descriptor, we need to start receiving the data again.
                _byteBufs = ctx.Alloc().CompositeBuffer();
            }
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            _byteBufs?.Release();
            _byteBufs = null;
            ctx.FireChannelInactive();
        }
    }
}
