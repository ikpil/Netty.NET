/*
 * Copyright 2021 The Netty Project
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
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051 // The source's sync() calls and its channel teardown take no cancellation.
public class DomainDatagramUnicastTest : DatagramUnicastSourceTest
{
    private static void RequireDomainDatagrams()
    {
        DomainSocketSourceTest.RequireDomainSockets();

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressFamilyNotSupported
            or SocketError.ProtocolNotSupported or SocketError.SocketNotSupported)
        {
            Assert.Skip("Unix datagram sockets are unavailable on this host: " + e.SocketErrorCode);
        }
    }

    protected override List<TestsuitePermutation.IBootstrapComboFactory<Bootstrap, Bootstrap>> NewFactories()
    {
        RequireDomainDatagrams();
        return SocketTestPermutation.INSTANCE.DomainDatagram();
    }

    protected override EndPoint NewSocketAddress()
    {
        return DomainSocketSourceTest.NewAddress();
    }

    [Fact]
    public void TestDefaultMaxMessagePerRead()
    {
        RequireDomainDatagrams();
        var channel = new NioDomainDatagramChannel();

        try
        {
            var allocator = Assert.IsAssignableFrom<IMaxMessagesRecvByteBufAllocator>(channel.Config().GetRecvByteBufAllocator());
            Assert.Equal(16, allocator.MaxMessagesPerRead());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public async Task TestBind()
    {
        await Run(TestContext.Current, async (_, cb) =>
        {
            IChannel channel = null;

            try
            {
                channel = await cb.Handler(new ChannelInboundHandlerAdapter()).BindAsync(NewSocketAddress());
                Assert.IsType<UnixDomainSocketEndPoint>(channel.LocalAddress());
            }
            finally
            {
                await CloseChannel(channel);
            }
        });
    }

    [Fact]
    public async Task TestConnectPathDoesNotExist()
    {
        await Run(TestContext.Current, async (_, cb) =>
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                cb.Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(NewSocketAddress()));
        });
    }

    [Fact]
    public async Task TestWriteReceiverPathDoesNotExist()
    {
        await Run(TestContext.Current, async (_, cb) =>
        {
            IChannel channel = await cb.Handler(new ChannelInboundHandlerAdapter()).BindAsync(NewSocketAddress());

            try
            {
                await Assert.ThrowsAsync<FileNotFoundException>(() => channel.WriteAndFlushAsync(
                    new DomainDatagramPacket(Unpooled.CopiedBuffer("test", Encoding.ASCII),
                        (UnixDomainSocketEndPoint)NewSocketAddress())));
            }
            finally
            {
                await CloseChannel(channel);
            }
        });
    }

    protected override bool IsConnected(IChannel channel)
    {
        return ((IDomainDatagramChannel)channel).IsConnected();
    }

    protected override Task<IChannel> SetupClientChannel(Bootstrap cb, byte[] bytes, CountDownLatch latch,
                                         StrongBox<Exception> errorRef)
    {
        cb.Handler(new ClientHandler(bytes, latch, errorRef));

        return cb.BindAsync(NewSocketAddress());
    }

    protected override Task<IChannel> SetupServerChannel(Bootstrap sb, byte[] bytes, EndPoint sender,
                                         CountDownLatch latch, StrongBox<Exception> errorRef,
                                         bool echo)
    {
        sb.Handler(new ServerHandler(bytes, sender, latch, errorRef, echo));

        return sb.BindAsync(NewSocketAddress());
    }

    protected override bool SupportDisconnect()
    {
        return false;
    }

    protected override Task Write(IChannel cc, ByteBuf buf, EndPoint remote, WrapType wrapType)
    {
        switch (wrapType)
        {
            case WrapType.DUP:
                return cc.WriteAsync(new DomainDatagramPacket(buf.RetainedDuplicate(), (UnixDomainSocketEndPoint) remote));
            case WrapType.SLICE:
                return cc.WriteAsync(new DomainDatagramPacket(buf.RetainedSlice(), (UnixDomainSocketEndPoint) remote));
            case WrapType.READ_ONLY:
                return cc.WriteAsync(new DomainDatagramPacket(buf.Retain().AsReadOnly(), (UnixDomainSocketEndPoint) remote));
            case WrapType.NONE:
                return cc.WriteAsync(new DomainDatagramPacket(buf.Retain(), (UnixDomainSocketEndPoint) remote));
            default:
                throw new UnreachableException("Unexpected wrap type: " + wrapType);
        }
    }

    private sealed class ClientHandler(byte[] bytes, CountDownLatch latch, StrongBox<Exception> errorRef)
            : SimpleChannelInboundHandler<DomainDatagramPacket>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, DomainDatagramPacket msg)
        {
            try
            {
                ByteBuf buf = msg.Content();
                Assert.Equal(bytes.Length, buf.ReadableBytes());

                for (int i = 0; i < bytes.Length; i++)
                {
                    Assert.Equal(bytes[i], buf.GetByte(buf.ReaderIndex() + i));
                }

                Assert.Equal(ctx.Channel().LocalAddress(), msg.Recipient());
            }
            finally
            {
                latch.CountDown();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Interlocked.CompareExchange(ref errorRef.Value, cause, null);
        }
    }

    private sealed class ServerHandler(byte[] bytes, EndPoint sender, CountDownLatch latch,
            StrongBox<Exception> errorRef, bool echo) : SimpleChannelInboundHandler<DomainDatagramPacket>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, DomainDatagramPacket msg)
        {
            try
            {
                if (sender == null)
                {
                    Assert.NotNull(msg.Sender());
                }
                else
                {
                    Assert.Equal(sender, msg.Sender());
                }

                ByteBuf buf = msg.Content();
                Assert.Equal(bytes.Length, buf.ReadableBytes());

                for (int i = 0; i < bytes.Length; i++)
                {
                    Assert.Equal(bytes[i], buf.GetByte(buf.ReaderIndex() + i));
                }

                // Test that the channel's localAddress is equal to the message's recipient
                Assert.Equal(ctx.Channel().LocalAddress(), msg.Recipient());

                if (echo)
                {
                    _ = ctx.WriteAndFlushAsync(new DomainDatagramPacket(buf.RetainedDuplicate(), msg.Sender()));
                }
            }
            finally
            {
                latch.CountDown();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Interlocked.CompareExchange(ref errorRef.Value, cause, null);
        }
    }
}
#pragma warning restore xUnit1051
