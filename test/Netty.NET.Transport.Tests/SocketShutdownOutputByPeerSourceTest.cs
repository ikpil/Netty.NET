/*
 * Copyright 2019 The Netty Project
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
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1069 // The Runner body observes TestContext.Current.CancellationToken in its blocking waits.
#pragma warning disable xUnit1051 // Peer socket operations and closes run independently of the test cancellation.
public class SocketShutdownOutputByPeerSourceTest : AbstractServerSocketTest
{
    [Fact(Timeout = 30000)]
    public async Task TestShutdownOutput()
    {
        await Run(TestContext.Current, TestShutdownOutput0);
    }

    private async Task TestShutdownOutput0(ServerBootstrap sb)
    {
        var cancellation = TestContext.Current.CancellationToken;
        TestHandler h = new TestHandler();
        Socket s = NewSocket();
        IChannel sc = null;

        try
        {
            sc = await sb.ChildHandler(h).ChildOption(ChannelOption.ALLOW_HALF_CLOSURE, true).BindAsync();

            await ConnectAsync(s, sc.LocalAddress());
            Write(s, 1);

            Assert.Equal(1, (int) await h.queue.Reader.ReadAsync(cancellation));

            Assert.True(h.ch.IsOpen());
            Assert.True(h.ch.IsActive());
            Assert.False(h.ch.IsInputShutdown());
            Assert.False(h.ch.IsOutputShutdown());

            ShutdownOutput(s);

            await h.halfClosure.Task.WaitAsync(cancellation);

            Assert.True(h.ch.IsOpen());
            Assert.True(h.ch.IsActive());
            Assert.True(h.ch.IsInputShutdown());
            Assert.False(h.ch.IsOutputShutdown());

            while (h.closure.Task.IsCompleted && Volatile.Read(ref h.halfClosureCount) != 1)
            {
                await Task.Delay(100, cancellation);
            }
        }
        finally
        {
            if (sc != null)
            {
                _ = sc.CloseAsync();
            }

            Close(s);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task TestShutdownOutputWithoutOption()
    {
        await Run(TestContext.Current, TestShutdownOutputWithoutOption0);
    }

    private async Task TestShutdownOutputWithoutOption0(ServerBootstrap sb)
    {
        var cancellation = TestContext.Current.CancellationToken;
        TestHandler h = new TestHandler();
        Socket s = NewSocket();
        IChannel sc = null;

        try
        {
            sc = await sb.ChildHandler(h).BindAsync();

            await ConnectAsync(s, sc.LocalAddress());
            Write(s, 1);

            Assert.Equal(1, (int) await h.queue.Reader.ReadAsync(cancellation));

            Assert.True(h.ch.IsOpen());
            Assert.True(h.ch.IsActive());
            Assert.False(h.ch.IsInputShutdown());
            Assert.False(h.ch.IsOutputShutdown());

            ShutdownOutput(s);

            await h.closure.Task.WaitAsync(cancellation);

            Assert.False(h.ch.IsOpen());
            Assert.False(h.ch.IsActive());
            Assert.True(h.ch.IsInputShutdown());
            Assert.True(h.ch.IsOutputShutdown());

            while (h.halfClosure.Task.IsCompleted && Volatile.Read(ref h.halfClosureCount) != 0)
            {
                await Task.Delay(100, cancellation);
            }
        }
        finally
        {
            if (sc != null)
            {
                _ = sc.CloseAsync();
            }

            Close(s);
        }
    }

    protected virtual bool Domain => false;

    protected override List<TestsuitePermutation.IBootstrapFactory<ServerBootstrap>> NewFactories()
    {
        if (!Domain)
        {
            return base.NewFactories();
        }

        DomainSocketSourceTest.RequireDomainSockets();

        return DomainSocketTestPermutation.INSTANCE.ServerDomainSocket();
    }

    protected override EndPoint NewSocketAddress()
    {
        return Domain ? DomainSocketTestPermutation.NewDomainSocketAddress() : base.NewSocketAddress();
    }

    // CLR: the source's abstract peer operations are virtual methods with the bodies of their overrides in the
    // concrete SocketShutdownOutputByPeerTest, whose source file carries this license header:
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
    // Each Domain branch is the EpollDomainSocketShutdownOutputByPeerTest (LinuxSocket) override.
    protected virtual void ShutdownOutput(Socket s)
    {
        s.Shutdown(SocketShutdown.Send);
    }

    protected virtual async Task ConnectAsync(Socket s, EndPoint address)
    {
        if (Domain)
        {
            await s.ConnectAsync(address);
            return;
        }

        // The CLR connect observes a CancellationToken that a CancellationTokenSource cancels after 10000 ms instead.
        using CancellationTokenSource timeout = new CancellationTokenSource(10000);
        await s.ConnectAsync(address, timeout.Token);
    }

    protected virtual void Close(Socket s)
    {
        s.Close();
    }

    protected virtual void Write(Socket s, int data)
    {
        if (Domain)
        {
            s.Send(BitConverter.GetBytes(data));
            return;
        }

        s.Send(new byte[] { (byte) data });
    }

    protected virtual Socket NewSocket()
    {
        if (Domain)
        {
            return DomainSocketSourceTest.NewSocket();
        }

        return new Socket(SocketType.Stream, ProtocolType.Tcp);
    }

    private sealed class TestHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        internal volatile IDuplexChannel ch;
        internal readonly Channel<byte> queue =
                Channel.CreateUnbounded<byte>();
        internal readonly TaskCompletionSource halfClosure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource closure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int halfClosureCount;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            ch = (IDuplexChannel) ctx.Channel();
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            closure.TrySetResult();
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            queue.Writer.TryWrite(msg.ReadByte());
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is ChannelInputShutdownEvent)
            {
                Interlocked.Increment(ref halfClosureCount);
                halfClosure.TrySetResult();
            }
        }
    }
}
#pragma warning restore xUnit1051
#pragma warning restore xUnit1069
