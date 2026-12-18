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
    private static readonly byte[] Data = new byte[1048576];

    static EpollSpliceTest()
    {
        Random.Shared.NextBytes(Data);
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

            for (int i = 0; i < Data.Length;)
            {
                int length = Math.Min(Random.Shared.Next(1024 * 64), Data.Length - i);
                _ = cc.WriteAndFlushAsync(Unpooled.WrappedBuffer(Data, i, length), token);
                i += length;
            }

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
