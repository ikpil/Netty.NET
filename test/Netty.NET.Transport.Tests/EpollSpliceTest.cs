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
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class EpollSpliceTest
{
    private const int SpliceLen = 32 * 1024;
    private static readonly byte[] Data = new byte[1048576];

    static EpollSpliceTest()
    {
        Random.Shared.NextBytes(Data);
    }

    [Fact(Timeout = 30000)]
    public async Task SpliceToSocket()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "splice requires Linux.");
        CancellationToken token = TestContext.Current.CancellationToken;
        var sh = new EchoHandler();
        var ch = new EchoHandler();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            IChannel sc = await new ServerBootstrap().Channel<NioServerSocketChannel>()
                .Group(group).ChildHandler(sh).BindAsync(NetUtil.LOCALHOST, 0, token);
            IChannel pc = await new ServerBootstrap().Channel<NioServerSocketChannel>()
                .Group(group).ChildHandler(new ProxyHandler(sc)).BindAsync(NetUtil.LOCALHOST, 0, token);
            IChannel cc = await new Bootstrap().Group(group).Channel<NioSocketChannel>()
                .Handler(ch).ConnectAsync(pc.LocalAddress(), token);

            WriteData(cc, token);

            foreach (var handler in new[] { ch, sh })
            {
                while (handler.Counter < Data.Length && sh.Exception == null && ch.Exception == null)
                {
                    await Task.Delay(50, token);
                }
            }

            await sh.Channel.CloseAsync(token);
            await ch.Channel.CloseAsync(token);
            await sc.CloseAsync(token);
            await pc.CloseAsync(token);

            if (sh.Exception != null && sh.Exception is not IOException)
            {
                throw sh.Exception;
            }

            if (ch.Exception != null && ch.Exception is not IOException)
            {
                throw ch.Exception;
            }

            if (sh.Exception != null || ch.Exception != null)
            {
                throw sh.Exception ?? ch.Exception;
            }
        }
        finally
        {
            await group.StopAsync();
        }
    }

    private static void WriteData(IChannel cc, CancellationToken token)
    {
        for (int i = 0; i < Data.Length;)
        {
            int length = Math.Min(Random.Shared.Next(1024 * 64), Data.Length - i);
            _ = cc.WriteAndFlushAsync(Unpooled.WrappedBuffer(Data, i, length), token);
            i += length;
        }
    }

    [Fact(Timeout = 10000)]
    public async Task SpliceToFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "splice requires Linux.");
        CancellationToken token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        string file = Path.GetTempFileName();
        var sh = new SpliceHandler(file);
        IChannel sc = null;
        IChannel cc = null;

        try
        {
            sc = await new ServerBootstrap().Channel<NioServerSocketChannel>()
                .Group(group).ChildHandler(sh).BindAsync(NetUtil.LOCALHOST, 0, token);
            cc = await new Bootstrap().Group(group).Channel<NioSocketChannel>()
                .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(sc.LocalAddress(), token);

            WriteData(cc, token);

            while (sh.Future2 == null || !sh.Future2.IsCompleted || !sh.Future.IsCompleted)
            {
                if (sh.Exception != null)
                {
                    break;
                }

                await Task.Delay(50, token);
            }

            await sc.CloseAsync(token);
            await cc.CloseAsync(token);

            if (sh.Exception != null && sh.Exception is not IOException)
            {
                throw sh.Exception;
            }

            byte[] written = new byte[Data.Length];
            using var input = File.OpenRead(file);
            Assert.Equal(written.Length, input.Read(written));
            Assert.Equal(Data, written);
        }
        finally
        {
            await group.StopAsync();
            sh.Fd?.Dispose();
            File.Delete(file);
        }
    }

    private sealed class ProxyHandler(IChannel server) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            ctx.Channel().Config().SetAutoRead(false);
            _ = Connect(ctx);
        }

        private async Task Connect(IChannelHandlerContext ctx)
        {
            try
            {
                IChannel peer = await new Bootstrap().Channel<NioSocketChannel>()
                    .Group(ctx.Channel().EventLoop()).Handler(new PeerHandler((NioSocketChannel)ctx.Channel()))
                    .ConnectAsync(server.LocalAddress(), CancellationToken.None);
                await peer.CloseFuture();
            }
            finally
            {
                await ctx.CloseAsync(CancellationToken.None);
            }
        }
    }

    private sealed class PeerHandler(NioSocketChannel ch) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext context)
        {
            var ch2 = (NioSocketChannel)context.Channel();
            // Integer.MAX_VALUE will splice infinitely.
            _ = Splice(ch, ch2, int.MaxValue);
            // Trigger multiple splices to see if partial splicing works as well.
            _ = Splice(ch2, ch, SpliceLen);
            ch.Config().SetAutoRead(true);
        }

        private static async Task Splice(NioSocketChannel source, NioSocketChannel target, int length)
        {
            try
            {
                do
                {
#pragma warning disable CS0618
                    await source.SpliceToAsync(target, length).ConfigureAwait(false);
#pragma warning restore CS0618
                } while (length != int.MaxValue);
            }
            catch (Exception)
            {
                await source.CloseAsync(CancellationToken.None);
            }
        }

        public override void ChannelInactive(IChannelHandlerContext context)
        {
            _ = context.CloseAsync();
        }
    }

    private sealed class EchoHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        internal volatile IChannel Channel;
        internal volatile int Counter;
        internal Exception Exception;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Channel = ctx.Channel();
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf input)
        {
            byte[] actual = new byte[input.ReadableBytes()];
            input.ReadBytes(actual);
            int lastIdx = Counter;

            for (int i = 0; i < actual.Length; i++)
            {
                Assert.Equal(Data[i + lastIdx], actual[i]);
            }

            if (Channel.Parent() != null)
            {
                _ = Channel.WriteAsync(Unpooled.WrappedBuffer(actual), CancellationToken.None);
            }

            Counter += actual.Length;
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            ctx.Flush();
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (Interlocked.CompareExchange(ref Exception, cause, null) == null)
            {
                _ = ctx.CloseAsync();
            }
        }
    }

    private sealed class SpliceHandler(string file) : ChannelInboundHandlerAdapter
    {
        internal SafeFileHandle Fd;
        internal volatile Task Future;
        internal volatile Task Future2;
        internal Exception Exception;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            var ch = (NioSocketChannel)ctx.Channel();
            Fd = File.OpenHandle(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

            // Splice two halves separately to test starting offset.
#pragma warning disable CS0618
            Future = ch.SpliceToAsync(Fd, 0, Data.Length / 2);
            Future2 = ch.SpliceToAsync(Fd, Data.Length / 2, Data.Length / 2);
#pragma warning restore CS0618
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (Interlocked.CompareExchange(ref Exception, cause, null) == null)
            {
                _ = ctx.CloseAsync();
            }
        }
    }
}
