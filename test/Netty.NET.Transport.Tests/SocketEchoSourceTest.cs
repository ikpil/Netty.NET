/*
 * Copyright 2012 The Netty Project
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
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1069 // The xUnit Timeout bounds the Runner body, whose polling loops have no timeout in the source.
#pragma warning disable xUnit1051 // The source's bind/connect/write/close calls and polling sleeps do not observe the test cancellation.
public class SocketEchoSourceTest : AbstractSocketTest, IClassFixture<SocketEchoSourceTest.GroupFixture>
{

    private static readonly Random random = new Random();
    internal static readonly byte[] data = new byte[1048576];

    private static IEventExecutorGroup group;

    static SocketEchoSourceTest()
    {
        new Random(random.Next()).NextBytes(data);
    }

    public sealed class GroupFixture : IDisposable
    {
        public GroupFixture()
        {
            CreateGroup();
        }

        public void Dispose()
        {
            DestroyGroup();
        }
    }

    internal static void CreateGroup()
    {
        group = new DefaultEventExecutorGroup(2);
    }

    internal static void DestroyGroup()
    {
        group.ShutdownGracefullyAsync().GetAwaiter().GetResult();
    }

    [Fact(Timeout = 30000)]
    public async Task TestSimpleEcho()
    {
        await Run(TestContext.Current, TestSimpleEcho0);
    }

    private async Task TestSimpleEcho0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestSimpleEcho0(sb, cb, false, true);
    }

    [Fact(Timeout = 30000)]
    public async Task TestSimpleEchoNotAutoRead()
    {
        await Run(TestContext.Current, TestSimpleEchoNotAutoRead0);
    }

    private async Task TestSimpleEchoNotAutoRead0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestSimpleEcho0(sb, cb, false, false);
    }

    [Fact]
    public async Task TestSimpleEchoWithAdditionalExecutor()
    {
        await Run(TestContext.Current, TestSimpleEchoWithAdditionalExecutor0);
    }

    private async Task TestSimpleEchoWithAdditionalExecutor0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestSimpleEcho0(sb, cb, true, true);
    }

    [Fact]
    public async Task TestSimpleEchoWithAdditionalExecutorNotAutoRead()
    {
        await Run(TestContext.Current, TestSimpleEchoWithAdditionalExecutorNotAutoRead0);
    }

    private async Task TestSimpleEchoWithAdditionalExecutorNotAutoRead0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestSimpleEcho0(sb, cb, true, false);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DomainEchoWithAdditionalExecutor(bool autoRead)
    {
        DomainSocketSourceTest.RequireDomainSockets();
        domain = true;
        await Run(TestContext.Current, (sb, cb) => TestSimpleEcho0(sb, cb, true, autoRead));
    }

    private bool domain;

    protected override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        return domain ? DomainSocketTestPermutation.INSTANCE.DomainSocket() : base.NewFactories();
    }

    protected override EndPoint NewSocketAddress()
    {
        return domain ? DomainSocketTestPermutation.NewDomainSocketAddress() : base.NewSocketAddress();
    }

    private static async Task TestSimpleEcho0(
            ServerBootstrap sb, Bootstrap cb, bool additionalExecutor, bool autoRead)
    {

        EchoHandler sh = new EchoHandler(autoRead);
        EchoHandler ch = new EchoHandler(autoRead);

        if (additionalExecutor)
        {
            sb.ChildHandler(new ActionChannelInitializer<IChannel>(c =>
            {
                c.Pipeline().AddLast(group, null, sh);
            }));
            cb.Handler(new ActionChannelInitializer<IChannel>(c =>
            {
                c.Pipeline().AddLast(group, null, ch);
            }));
        }
        else
        {
            sb.ChildHandler(sh);
            sb.Handler(new StackTracePrintingHandler());
            cb.Handler(ch);
        }

        sb.ChildOption(ChannelOption.AUTO_READ, autoRead);
        cb.Option(ChannelOption.AUTO_READ, autoRead);

        IChannel sc = await sb.BindAsync();
        IChannel cc = await cb.ConnectAsync(sc.LocalAddress());

        Random rng = new Random(random.Next());

        for (int i = 0; i < data.Length;)
        {
            int length = Math.Min(rng.Next(1024 * 64), data.Length - i);
            ByteBuf buf = RandomBufferType(cc.Alloc(), data, i, length);
            _ = cc.WriteAndFlushAsync(buf);
            i += length;
        }

        // CLR: Thread.sleep(50) is an awaited Task.Delay(50), "a task that completes after a specified number of
        // milliseconds" (https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.delay).
        while (ch.counter < data.Length)
        {
            if (sh.exception.Get() != null)
            {
                break;
            }
            if (ch.exception.Get() != null)
            {
                break;
            }

            await Task.Delay(50);
        }

        while (sh.counter < data.Length)
        {
            if (sh.exception.Get() != null)
            {
                break;
            }
            if (ch.exception.Get() != null)
            {
                break;
            }

            await Task.Delay(50);
        }

        await sh.channel.CloseAsync();
        await ch.channel.CloseAsync();
        await sc.CloseAsync();

        if (sh.exception.Get() != null && !(sh.exception.Get() is IOException))
        {
            throw sh.exception.Get();
        }
        if (ch.exception.Get() != null && !(ch.exception.Get() is IOException))
        {
            throw ch.exception.Get();
        }
        if (sh.exception.Get() != null)
        {
            throw sh.exception.Get();
        }
        if (ch.exception.Get() != null)
        {
            throw ch.exception.Get();
        }
    }

    private sealed class StackTracePrintingHandler : ChannelInboundHandlerAdapter
    {
        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            PrintStackTrace(cause);
        }
    }

    private static void PrintStackTrace(Exception cause)
    {
        Console.Error.WriteLine(cause);
    }

    private class EchoHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        private readonly bool autoRead;
        internal volatile IChannel channel;
        internal readonly AtomicReference<Exception> exception = new AtomicReference<Exception>();
        internal volatile int counter;

        internal EchoHandler(bool autoRead)
        {
            this.autoRead = autoRead;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            channel = ctx.Channel();

            if (!autoRead)
            {
                ctx.Read();
            }
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf @in)
        {
            byte[] actual = new byte[@in.ReadableBytes()];
            @in.ReadBytes(actual);

            int lastIdx = counter;

            for (int i = 0; i < actual.Length; i ++)
            {
                Assert.Equal(data[i + lastIdx], actual[i]);
            }

            // Update the counter before calling write(...) as write could in theory trigger another channelRead(...)
            // which then would use the wrong lastIdx.
            counter += actual.Length;

            if (channel.Parent() != null)
            {
                _ = channel.WriteAsync(RandomBufferType(channel.Alloc(), actual, 0, actual.Length));
            }
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            try
            {
                ctx.Flush();
            }
            finally
            {
                if (!autoRead)
                {
                    ctx.Read();
                }
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx,
                Exception cause)
        {
            if (exception.CompareAndSet(null, cause))
            {
                PrintStackTrace(cause);
                _ = ctx.CloseAsync();
            }
        }
    }
}
#pragma warning restore xUnit1051
#pragma warning restore xUnit1069
