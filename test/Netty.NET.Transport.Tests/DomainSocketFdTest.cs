/*
 * Copyright 2015 The Netty Project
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
using System.Net;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public abstract class AbstractDomainSocketFdTest : AbstractSocketTest
{
    protected override EndPoint NewSocketAddress()
    {
        return DomainSocketTestPermutation.NewDomainSocketAddress();
    }

    protected override List<TestsuitePermutation.IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The SCM_RIGHTS transport uses Linux msghdr.");
        return DomainSocketTestPermutation.INSTANCE.DomainSocket();
    }
}

public class DomainSocketFdTest : AbstractDomainSocketFdTest
{
    [Fact(Timeout = 30000)]
    public async Task TestSendRecvFd()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, (sb, cb) => TestSendRecvFd0(sb, cb, token));
    }

    private static async Task TestSendRecvFd0(ServerBootstrap sb, Bootstrap cb, CancellationToken token)
    {
        var queue = Channel.CreateBounded<object>(1);
        sb.ChildHandler(new ServerHandler(queue.Writer));
        cb.Handler(new ClientHandler(queue.Writer));
        cb.Option(ChannelOption.DOMAIN_SOCKET_READ_MODE, DomainSocketReadMode.FILE_DESCRIPTORS);

        IChannel sc = await sb.BindAsync(token);
        IChannel cc = null;
        object received;

        try
        {
            cc = await cb.ConnectAsync(sc.LocalAddress(), token);
            received = await queue.Reader.ReadAsync(token);
        }
        finally
        {
            await Task.WhenAll(cc?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                sc.CloseAsync(CancellationToken.None));
        }

        if (received is Exception cause)
        {
            ExceptionDispatchInfo.Throw(cause);
        }

        using var fd = Assert.IsType<SafeFileHandle>(received);
        Assert.False(fd.IsClosed);
        fd.Close();
        Assert.True(fd.IsClosed);
        Assert.False(queue.Reader.TryRead(out _));
    }

    private sealed class ServerHandler(ChannelWriter<object> queue) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            _ = SendFd(ctx);
        }

        private async Task SendFd(IChannelHandlerContext ctx)
        {
            // Create new channel and obtain a file descriptor from it.
            var ch = new NioDomainSocketChannel();

            try
            {
                await ctx.WriteAndFlushAsync(ch.Fd(), CancellationToken.None);
            }
            catch (Exception cause)
            {
                queue.TryWrite(cause);
            }
            finally
            {
                ch.CloseForcibly();
            }
        }
    }

    private sealed class ClientHandler(ChannelWriter<object> queue) : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            var fd = (SafeFileHandle)msg;
            if (!queue.TryWrite(fd))
            {
                fd.Dispose();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            queue.TryWrite(cause);
            _ = ctx.CloseAsync();
        }
    }
}
