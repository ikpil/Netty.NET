/*
 * Copyright 2020 The Netty Project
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
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Codec.Quic.Tests;

// QuicStreamLimitChangedEvent follows the peer's stream limits that msquic reports
// (QuicConnectionOptions.StreamCapacityCallback, docs/codec-classes-quic-porting.md): once when the connection is
// established and again when the peer allows more streams.
//
// CLR-inapplicable (docs/codec-native-quic-porting-manifest.json):
// testStreamLimitEnforcedWhenCreatingViaServerBidirectional and testStreamLimitEnforcedWhenCreatingViaServerUnidirectional
// expect the server's second createStream to fail with QuicException when the client allows one stream of the type.
// System.Net.Quic does not report the client's initial stream limits to a server connection
// (QuicServerConnectionOptions.StreamCapacityCallback is not called for them, measured with .NET 10.0.11), so the
// server cannot fail the stream early: its second OpenOutboundStreamAsync waits for stream capacity, and the test only
// ends when the idle timeout closes the connection (ClosedChannelException).
public class QuicStreamLimitTest : AbstractQuicTest
{

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestStreamLimitEnforcedWhenCreatingViaClientBidirectional(IExecutor executor)
    {
        await TestClientStreamLimit(executor, QuicStreamType.BIDIRECTIONAL, retryAfterLimitRestored: false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestStreamLimitEnforcedWhenCreatingViaClientUnidirectional(IExecutor executor)
    {
        await TestClientStreamLimit(executor, QuicStreamType.UNIDIRECTIONAL, retryAfterLimitRestored: false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestStreamCreationSucceedsAfterFailedCreationAndLimitRestoredViaClientBidirectional(
            IExecutor executor)
    {
        await TestClientStreamLimit(executor, QuicStreamType.BIDIRECTIONAL, retryAfterLimitRestored: true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestStreamCreationSucceedsAfterFailedCreationAndLimitRestoredViaClientUnidirectional(
            IExecutor executor)
    {
        await TestClientStreamLimit(executor, QuicStreamType.UNIDIRECTIONAL, retryAfterLimitRestored: true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestStreamLimitRestoredWhenStreamClosedBeforeEndOfInput(IExecutor executor)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        QuicChannelValidationHandler serverHandler = new QuicChannelValidationHandler();
        IChannel server = await QuicTestUtils.NewServer(
                QuicTestUtils.NewQuicServerBuilder(executor).InitialMaxStreamsBidirectional(1),
                InsecureQuicTokenHandler.INSTANCE, serverHandler, new CloseOnReadHandler());
        IChannel channel = null;
        using SemaphoreSlim streamLimitChanged = new SemaphoreSlim(0);
        QuicChannelValidationHandler clientHandler = new StreamCreditChangedHandler(streamLimitChanged);

        try
        {
            IPEndPoint address = (IPEndPoint) server.LocalAddress();
            channel = await QuicTestUtils.NewClient(executor);
            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(clientHandler)
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(address)
                    .ConnectAsync(cancellationToken);
            Assert.True(await streamLimitChanged.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));

            // Each stream uses the only stream the server allows, so the next one can only be created once the
            // server completed the previous one.
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(1, quicChannel.PeerAllowedStreams(QuicStreamType.BIDIRECTIONAL));
                IQuicStreamChannel stream = await quicChannel.CreateStreamAsync(QuicStreamType.BIDIRECTIONAL,
                        new ClientStreamHandler(), cancellationToken);
                await stream.WriteAndFlushAsync(Unpooled.DirectBuffer().WriteZero(8), cancellationToken);
                await stream.CloseFuture().WaitAsync(cancellationToken);
                Assert.True(await streamLimitChanged.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken),
                        "server did not complete stream " + stream.StreamId());
            }

            await quicChannel.CloseAsync(cancellationToken);
            serverHandler.AssertState();
            clientHandler.AssertState();
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(server);
            await QuicTestUtils.CloseIfNotNull(channel);
            Shutdown(executor);
        }
    }

    private static async Task TestClientStreamLimit(IExecutor executor, QuicStreamType type,
            bool retryAfterLimitRestored, CancellationToken cancellationToken)
    {
        QuicChannelValidationHandler serverHandler = new QuicChannelValidationHandler();
        IChannel server = await QuicTestUtils.NewServer(
                QuicTestUtils.NewQuicServerBuilder(executor).InitialMaxStreamsBidirectional(1)
                        .InitialMaxStreamsUnidirectional(1),
                InsecureQuicTokenHandler.INSTANCE,
                serverHandler, new CloseOnInputShutdownReadCompleteHandler());
        IPEndPoint address = (IPEndPoint) server.LocalAddress();
        IChannel channel = await QuicTestUtils.NewClient(executor);

        using CountdownEvent latch = new CountdownEvent(1);
        using CountdownEvent latch2 = new CountdownEvent(1);
        QuicChannelValidationHandler clientHandler = new StreamLimitChangedHandler(latch, latch2);

        try
        {
            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(clientHandler)
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(address)
                    .ConnectAsync(cancellationToken);
            Assert.True(latch.Wait(TIMEOUT, cancellationToken));
            Assert.Equal(1, quicChannel.PeerAllowedStreams(QuicStreamType.UNIDIRECTIONAL));
            Assert.Equal(1, quicChannel.PeerAllowedStreams(QuicStreamType.BIDIRECTIONAL));
            IQuicStreamChannel stream = await quicChannel.CreateStreamAsync(
                    type, new ChannelInboundHandlerAdapter(), cancellationToken);

            Assert.Equal(0, quicChannel.PeerAllowedStreams(type));

            // Second stream creation should fail.
            Exception cause = await Cause(quicChannel.CreateStreamAsync(
                    type, new ChannelInboundHandlerAdapter(), cancellationToken));
            Assert.IsAssignableFrom<QuicException>(cause);

            if (retryAfterLimitRestored)
            {
                // Repeated failed creations while the limit is exhausted must not consume stream ids.
                for (int i = 0; i < 5; i++)
                {
                    Exception repeatedCause = await Cause(quicChannel.CreateStreamAsync(
                            type, new ChannelInboundHandlerAdapter(), cancellationToken));
                    Assert.IsAssignableFrom<QuicException>(repeatedCause);
                }
            }

            await stream.CloseAsync(cancellationToken);
            Assert.True(latch2.Wait(TIMEOUT, cancellationToken));

            Assert.Equal(1, quicChannel.PeerAllowedStreams(type));
            if (retryAfterLimitRestored)
            {
                IQuicStreamChannel stream2 = await quicChannel.CreateStreamAsync(
                        type, new ChannelInboundHandlerAdapter(), cancellationToken);
                Assert.Equal(stream.StreamId() + 4, stream2.StreamId());

                await stream2.CloseAsync(cancellationToken);
            }

            await quicChannel.CloseAsync(cancellationToken);

            serverHandler.AssertState();
            clientHandler.AssertState();
        }
        finally
        {
            await server.CloseAsync(CancellationToken.None);
            // Close the parent Datagram channel as well.
            await channel.CloseAsync(CancellationToken.None);

            Shutdown(executor);
        }
    }

    private sealed class ClientStreamHandler : ChannelInboundHandlerAdapter
    {
        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                // The server closed its side, now send our FIN.
                _ = ctx.CloseAsync();
            }

            ctx.FireUserEventTriggered(evt);
        }
    }

    // The anonymous server stream handler of testStreamLimitEnforcedWhenCreatingViaClient.
    private sealed class CloseOnInputShutdownReadCompleteHandler : ChannelInboundHandlerAdapter
    {
        public override bool IsSharable()
        {
            return true;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                ctx.CloseAsync();
            }
        }
    }

    // The anonymous client QuicChannelValidationHandler of testStreamLimitEnforcedWhenCreatingViaClient.
    private sealed class StreamLimitChangedHandler : QuicChannelValidationHandler
    {
        private readonly CountdownEvent latch;
        private readonly CountdownEvent latch2;

        internal StreamLimitChangedHandler(CountdownEvent latch, CountdownEvent latch2)
        {
            this.latch = latch;
            this.latch2 = latch2;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is QuicStreamLimitChangedEvent)
            {
                if (latch.CurrentCount == 0)
                {
                    CountDown(latch2);
                }
                else
                {
                    CountDown(latch);
                }
            }

            base.UserEventTriggered(ctx, evt);
        }
    }

    private sealed class CloseOnReadHandler : ChannelInboundHandlerAdapter
    {
        public override bool IsSharable()
        {
            return true;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object message)
        {
            ReferenceCountUtil.Release(message);
            // Close the stream before the FIN of the remote peer was received.
            _ = ctx.CloseAsync();
        }
    }

    private sealed class StreamCreditChangedHandler : QuicChannelValidationHandler
    {
        private readonly SemaphoreSlim _streamLimitChanged;

        internal StreamCreditChangedHandler(SemaphoreSlim streamLimitChanged)
        {
            _streamLimitChanged = streamLimitChanged;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is QuicStreamLimitChangedEvent)
            {
                _streamLimitChanged.Release();
            }

            base.UserEventTriggered(ctx, evt);
        }
    }

    private static void CountDown(CountdownEvent latch)
    {
        if (latch.CurrentCount > 0)
        {
            latch.Signal();
        }
    }

    private static async Task<Exception> Cause(Task task)
    {
        try
        {
            await task;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }
}
