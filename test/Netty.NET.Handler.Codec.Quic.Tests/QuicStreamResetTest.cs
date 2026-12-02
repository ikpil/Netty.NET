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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Channels = System.Threading.Channels;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class QuicStreamResetTest : AbstractQuicTest
{
    private const int ErrorCode = 100;
    private const int Window = 16 * 1024;
    // Well below the connection idle timeout, which would close the stream too.
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);
    private static readonly object FinFrame = new object();

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedThenShutdownOutputClosesStream(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, true, false, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedThenShutdownOutputClosesStreamReadFrames(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, true, true, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedThenShutdownOutputClosesStreamNoHalfClosure(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, true, false, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedThenShutdownOutputClosesStreamReadFramesNoHalfClosure(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, true, true, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestFinReceivedThenShutdownOutputClosesStream(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, false, false, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestFinReceivedThenShutdownOutputClosesStreamReadFrames(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, false, true, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedAfterShutdownOutputClosesStream(IExecutor executor)
    {
        await TestEndOfInputThenShutdownOutputClosesStream(executor, true, false, true,
                TestContext.Current.CancellationToken, shutdownOutputFirst: true);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedAfterFinReceived(IExecutor executor)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel server = null;
        IChannel channel = null;

        try
        {
            ServerStreams serverStreams = new ServerStreams();
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), serverStreams);
            channel = await QuicTestUtils.NewClient(executor);
            IQuicChannel quicChannel = await Connect(channel, server, cancellationToken);

            EventCollector collector = new EventCollector();
            IQuicStreamChannel clientStream = await quicChannel.CreateStreamAsync(
                    QuicStreamType.BIDIRECTIONAL, collector, cancellationToken);
            IQuicStreamChannel serverStream = await serverStreams.Open(clientStream, cancellationToken);

            await serverStream.ShutdownOutputAsync().WaitAsync(cancellationToken);
            Assert.Same(ChannelInputShutdownEvent.INSTANCE, await collector.Next(cancellationToken));
            Assert.Same(ChannelInputShutdownReadComplete.INSTANCE, await collector.Next(cancellationToken));

            // System.Net.Quic may skip the abort if the write side is already closed.
            await serverStream.ShutdownOutputAsync(ErrorCode).WaitAsync(cancellationToken);

            IQuicStreamChannel barrier = await quicChannel.CreateStreamAsync(
                    QuicStreamType.BIDIRECTIONAL, new ChannelInboundHandlerAdapter(), cancellationToken);
            IQuicStreamChannel serverBarrier = await serverStreams.Open(barrier, cancellationToken);
            await serverBarrier.ShutdownOutputAsync().WaitAsync(cancellationToken);
            await barrier.ShutdownOutputAsync().WaitAsync(cancellationToken);
            await barrier.CloseFuture().WaitAsync(CloseTimeout, cancellationToken);

            await clientStream.ShutdownOutputAsync().WaitAsync(cancellationToken);
            await clientStream.CloseFuture().WaitAsync(CloseTimeout, cancellationToken);

            Assert.False(await HasStream(clientStream, cancellationToken));
            Assert.False(collector.HasEvents());

            await quicChannel.CloseAsync(cancellationToken);
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(channel);
            await QuicTestUtils.CloseIfNotNull(server);

            Shutdown(executor);
        }
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedAfterCloseRemovesStream(IExecutor executor)
    {
        await TestResetAfterEarlyClose(executor, closeOnRead: false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedWhileDrainingRemovesStream(IExecutor executor)
    {
        await TestResetAfterEarlyClose(executor, closeOnRead: true, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestResetReceivedOnUnidirectionalStream(IExecutor executor)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel server = null;
        IChannel channel = null;

        try
        {
            EventCollector serverCollector = new EventCollector();
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), serverCollector);
            channel = await QuicTestUtils.NewClient(executor);
            IQuicChannel quicChannel = await Connect(channel, server, cancellationToken);

            IQuicStreamChannel clientStream = await quicChannel.CreateStreamAsync(
                    QuicStreamType.UNIDIRECTIONAL, new ChannelInboundHandlerAdapter(), cancellationToken);
            await clientStream.WriteAndFlushAsync(Unpooled.Buffer().WriteByte(0), cancellationToken);
            await clientStream.ShutdownOutputAsync(ErrorCode).WaitAsync(cancellationToken);

            IQuicStreamChannel serverStream = await AssertReset(serverCollector, cancellationToken);
            Assert.True(await HasStream(serverStream, cancellationToken));
            await serverStream.CloseAsync(cancellationToken);

            Assert.False(await HasStream(serverStream, cancellationToken));
            Assert.False(serverCollector.HasEvents());

            await quicChannel.CloseAsync(cancellationToken);
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(channel);
            await QuicTestUtils.CloseIfNotNull(server);

            Shutdown(executor);
        }
    }

    private static async Task TestEndOfInputThenShutdownOutputClosesStream(IExecutor executor, bool reset,
            bool readFrames, bool allowHalfClosure, CancellationToken cancellationToken, bool shutdownOutputFirst = false)
    {
        IChannel server = null;
        IChannel channel = null;

        try
        {
            ServerStreams serverStreams = new ServerStreams();
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), serverStreams);
            channel = await QuicTestUtils.NewClient(executor);
            IQuicChannel quicChannel = await Connect(channel, server, cancellationToken);

            EventCollector collector = new EventCollector();
            IQuicStreamChannel clientStream = await quicChannel.NewStreamBootstrap()
                    .Type(QuicStreamType.BIDIRECTIONAL)
                    .Option(QuicChannelOption.READ_FRAMES, readFrames)
                    .Option(ChannelOption.ALLOW_HALF_CLOSURE, allowHalfClosure)
                    .Handler(collector)
                    .CreateAsync(cancellationToken);
            IQuicStreamChannel serverStream = await serverStreams.Open(clientStream, cancellationToken);

            if (shutdownOutputFirst)
            {
                await clientStream.ShutdownOutputAsync().WaitAsync(cancellationToken);
            }

            if (reset)
            {
                await serverStream.ShutdownOutputAsync(ErrorCode).WaitAsync(cancellationToken);
                await AssertReset(collector, cancellationToken);
            }
            else
            {
                await serverStream.ShutdownOutputAsync().WaitAsync(cancellationToken);

                if (readFrames)
                {
                    Assert.Same(FinFrame, await collector.Next(cancellationToken));
                }

                Assert.Same(ChannelInputShutdownEvent.INSTANCE, await collector.Next(cancellationToken));
                Assert.Same(ChannelInputShutdownReadComplete.INSTANCE, await collector.Next(cancellationToken));
            }

            if (!shutdownOutputFirst)
            {
                Assert.True(clientStream.IsInputShutdown());
                Assert.True(clientStream.IsActive());
                Assert.True(await HasStream(clientStream, cancellationToken));

                await clientStream.ShutdownOutputAsync().WaitAsync(cancellationToken);
            }

            await clientStream.CloseFuture().WaitAsync(CloseTimeout, cancellationToken);

            Assert.False(await HasStream(clientStream, cancellationToken));
            Assert.False(collector.HasEvents());

            await quicChannel.CloseAsync(cancellationToken);
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(channel);
            await QuicTestUtils.CloseIfNotNull(server);

            Shutdown(executor);
        }
    }

    private static async Task TestResetAfterEarlyClose(IExecutor executor, bool closeOnRead,
                                                       CancellationToken cancellationToken)
    {
        const int ResponseSize = 4 * Window;
        IChannel server = null;
        IChannel channel = null;

        try
        {
            ServerStreams serverStreams = new ServerStreams();
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), serverStreams);
            channel = closeOnRead
                    ? await QuicTestUtils.NewClient(QuicTestUtils.NewQuicClientBuilder(executor)
                            .InitialMaxStreamDataBidirectionalLocal(Window))
                    : await QuicTestUtils.NewClient(executor);
            IQuicChannel quicChannel = await Connect(channel, server, cancellationToken);

            CloseOnFirstReadHandler closeOnFirstRead = new CloseOnFirstReadHandler();
            IChannelHandler handler = closeOnRead ? closeOnFirstRead : new ChannelInboundHandlerAdapter();
            IQuicStreamChannel clientStream = await quicChannel.CreateStreamAsync(
                    QuicStreamType.BIDIRECTIONAL, handler, cancellationToken);
            IQuicStreamChannel serverStream = await serverStreams.Open(clientStream, cancellationToken);
            Assert.True(await HasStream(clientStream, cancellationToken));

            Task responseWrite = Task.CompletedTask;
            if (closeOnRead)
            {
                responseWrite = serverStream.WriteAndFlushAsync(
                        Unpooled.DirectBuffer(ResponseSize).WriteZero(ResponseSize), cancellationToken);
                int received = await closeOnFirstRead.FirstRead().WaitAsync(EventTimeout, cancellationToken);
                Assert.InRange(received, 1, ResponseSize - 1);
                await clientStream.CloseFuture().WaitAsync(CloseTimeout, cancellationToken);
            }
            else
            {
                await clientStream.CloseAsync(cancellationToken);
            }

            // The managed channel releases the stream on close; MsQuic owns the remaining input.
            Assert.False(await HasStream(clientStream, cancellationToken));
            await serverStream.ShutdownOutputAsync(ErrorCode).WaitAsync(cancellationToken);
            Assert.False(await HasStream(clientStream, cancellationToken));

            try
            {
                await responseWrite.WaitAsync(cancellationToken);
            }
            catch (ChannelOutputShutdownException)
            {
                // Closing the receiver can stop a response that is still being sent.
            }

            await quicChannel.CloseAsync(cancellationToken);
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(channel);
            await QuicTestUtils.CloseIfNotNull(server);

            Shutdown(executor);
        }
    }

    private static Task<IQuicChannel> Connect(IChannel channel, IChannel server, CancellationToken cancellationToken)
    {
        return QuicTestUtils.NewQuicChannelBootstrap(channel)
                .Handler(new ChannelInboundHandlerAdapter())
                .StreamHandler(new ChannelInboundHandlerAdapter())
                .RemoteAddress(server.LocalAddress())
                .ConnectAsync(cancellationToken);
    }

    private static async Task<IQuicStreamChannel> AssertReset(EventCollector collector,
                                                            CancellationToken cancellationToken)
    {
        var (cause, stream, active, inputShutdown) = Assert.IsType<(Exception, IQuicStreamChannel, bool, bool)>(
                await collector.Next(cancellationToken));

        QuicStreamResetException reset = Assert.IsType<QuicStreamResetException>(cause);
        Assert.Equal(ErrorCode, reset.ApplicationProtocolCode());
        Assert.True(active);
        Assert.True(inputShutdown);

        return stream;
    }

    private sealed class CloseOnFirstReadHandler : ChannelInboundHandlerAdapter
    {
        private readonly TaskCompletionSource<int> _firstRead =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            int received = ((ByteBuf) msg).ReadableBytes();
            ReferenceCountUtil.Release(msg);
            _ = ctx.CloseAsync();
            _firstRead.TrySetResult(received);
        }

        internal Task<int> FirstRead()
        {
            return _firstRead.Task;
        }
    }

    private static Task<bool> HasStream(IQuicStreamChannel stream, CancellationToken cancellationToken)
    {
        MsQuicChannel parent = (MsQuicChannel) stream.Parent();
        return parent.EventLoop().SubmitAsync(() => parent.HasStream(stream.StreamId()), cancellationToken);
    }

    /** Keeps the server side of streams so tests can act on them. */
    private sealed class ServerStreams : ChannelInboundHandlerAdapter
    {
        private readonly Channels.Channel<IQuicStreamChannel> _streams =
                Channels.Channel.CreateUnbounded<IQuicStreamChannel>();

        public override bool IsSharable()
        {
            return true;
        }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            _streams.Writer.TryWrite((IQuicStreamChannel) ctx.Channel());
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
        }

        /** Opens the stream on the server by writing to it from the client. */
        internal async Task<IQuicStreamChannel> Open(IQuicStreamChannel clientStream, CancellationToken cancellationToken)
        {
            await clientStream.WriteAndFlushAsync(Unpooled.Buffer().WriteByte(0), cancellationToken);
            return await _streams.Reader.ReadAsync(cancellationToken).AsTask().WaitAsync(EventTimeout, cancellationToken);
        }
    }

    /** Records stream reset exceptions and graceful end-of-input signals. */
    private sealed class EventCollector : ChannelInboundHandlerAdapter
    {
        private readonly Channels.Channel<object> _events = Channels.Channel.CreateUnbounded<object>();

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            if (msg is IQuicStreamFrame frame && frame.HasFin())
            {
                _events.Writer.TryWrite(FinFrame);
            }

            ReferenceCountUtil.Release(msg);
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownEvent.INSTANCE || evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                _events.Writer.TryWrite(evt);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            IQuicStreamChannel stream = (IQuicStreamChannel) ctx.Channel();
            _events.Writer.TryWrite((cause, stream, stream.IsActive(), stream.IsInputShutdown()));
        }

        internal Task<object> Next(CancellationToken cancellationToken)
        {
            return _events.Reader.ReadAsync(cancellationToken).AsTask().WaitAsync(EventTimeout, cancellationToken);
        }

        internal bool HasEvents()
        {
            return _events.Reader.TryPeek(out _);
        }
    }
}
