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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class QuicStreamChannelCloseTest : AbstractQuicTest
{

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCloseFromServerWhileInActiveUnidirectional(IExecutor executor)
    {
        await TestCloseFromServerWhileInActive(executor, QuicStreamType.UNIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCloseFromServerWhileInActiveBidirectional(IExecutor executor)
    {
        await TestCloseFromServerWhileInActive(executor, QuicStreamType.BIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestHalfCloseFromServerWhileInActiveUnidirectional(IExecutor executor)
    {
        await TestCloseFromServerWhileInActive(executor, QuicStreamType.UNIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestHalfCloseFromServerWhileInActiveBidirectional(IExecutor executor)
    {
        await TestCloseFromServerWhileInActive(executor, QuicStreamType.BIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    private static async Task TestCloseFromServerWhileInActive(IExecutor executor, QuicStreamType type,
                                                               bool halfClose, CancellationToken cancellationToken)
    {
        IChannel server = null;
        IChannel channel = null;

        try
        {
            TaskCompletionSource<IChannel> streamPromise =
                    new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
            QuicChannelValidationHandler serverHandler = new StreamCreationHandler(type, halfClose, streamPromise);
            server = await QuicTestUtils.NewServer(executor, serverHandler,
                    new ChannelInboundHandlerAdapter());
            channel = await QuicTestUtils.NewClient(executor);

            QuicChannelValidationHandler clientHandler = new QuicChannelValidationHandler();

            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(clientHandler)
                    .StreamHandler(new StreamHandler())
                    .RemoteAddress(server.LocalAddress())
                    .ConnectAsync(cancellationToken);

            IChannel streamChannel = await streamPromise.Task.WaitAsync(cancellationToken);

            // Wait for the steam to close. It needs to happen before the 5-second connection idle timeout.
            await streamChannel.CloseFuture().WaitAsync(TimeSpan.FromMilliseconds(3000), cancellationToken);

            _ = streamChannel.Parent().CloseAsync();

            // Wait till the client was closed
            await quicChannel.CloseFuture().WaitAsync(cancellationToken);

            serverHandler.AssertState();
            clientHandler.AssertState();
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
    public async Task TestCloseFromClientWhileInActiveUnidirectional(IExecutor executor)
    {
        await TestCloseFromClientWhileInActive(executor, QuicStreamType.UNIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCloseFromClientWhileInActiveBidirectional(IExecutor executor)
    {
        await TestCloseFromClientWhileInActive(executor, QuicStreamType.BIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestHalfCloseFromClientWhileInActiveUnidirectional(IExecutor executor)
    {
        await TestCloseFromClientWhileInActive(executor, QuicStreamType.UNIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestHalfCloseFromClientWhileInActiveBidirectional(IExecutor executor)
    {
        await TestCloseFromClientWhileInActive(executor, QuicStreamType.BIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    private static async Task TestCloseFromClientWhileInActive(IExecutor executor, QuicStreamType type,
                                                               bool halfClose, CancellationToken cancellationToken)
    {
        IChannel server = null;
        IChannel channel = null;

        try
        {
            TaskCompletionSource<IChannel> streamPromise =
                    new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
            QuicChannelValidationHandler serverHandler = new QuicChannelValidationHandler();
            server = await QuicTestUtils.NewServer(executor, serverHandler, new StreamHandler());
            channel = await QuicTestUtils.NewClient(executor);

            StreamCreationHandler creationHandler = new StreamCreationHandler(type, halfClose, streamPromise);
            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(creationHandler)
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(server.LocalAddress())
                    .ConnectAsync(cancellationToken);

            IChannel streamChannel = await streamPromise.Task.WaitAsync(cancellationToken);

            // Wait for the steam to close. It needs to happen before the 5-second connection idle timeout.
            await streamChannel.CloseFuture().WaitAsync(TimeSpan.FromMilliseconds(3000), cancellationToken);

            _ = streamChannel.Parent().CloseAsync();

            // Wait till the client was closed
            await quicChannel.CloseFuture().WaitAsync(cancellationToken);

            serverHandler.AssertState();
            creationHandler.AssertState();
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
    public async Task TestWriteToUnidirectionalAfterShutdownOutput(IExecutor executor)
    {
        await TestWriteAfterClosedOrShutdown(executor, QuicStreamType.UNIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestWriteToBidirectionalAfterShutdownOutput(IExecutor executor)
    {
        await TestWriteAfterClosedOrShutdown(executor, QuicStreamType.BIDIRECTIONAL, true,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestWriteToUnidirectionalAfterClose(IExecutor executor)
    {
        await TestWriteAfterClosedOrShutdown(executor, QuicStreamType.UNIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestWriteToBidirectionalAfterClose(IExecutor executor)
    {
        await TestWriteAfterClosedOrShutdown(executor, QuicStreamType.BIDIRECTIONAL, false,
                TestContext.Current.CancellationToken);
    }

    private static async Task TestWriteAfterClosedOrShutdown(IExecutor executor, QuicStreamType type,
                                                             bool halfClose, CancellationToken cancellationToken)
    {
        IChannel server = null;
        IChannel channel = null;

        try
        {
            TaskCompletionSource<IChannel> streamPromise =
                    new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), new StreamHandler());
            channel = await QuicTestUtils.NewClient(executor);

            StreamCreationAndTearDownHandler creationHandler =
                    new StreamCreationAndTearDownHandler(type, halfClose, streamPromise);
            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(creationHandler)
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(server.LocalAddress())
                    .ConnectAsync(cancellationToken);

            // ChannelOutputShutdownException should only be used when its a BIDIRECTIONAL channel and half-closure
            // is used.
            Exception cause = await Cause(streamPromise.Task.WaitAsync(cancellationToken));

            if (halfClose && type != QuicStreamType.UNIDIRECTIONAL)
            {
                Assert.IsAssignableFrom<ChannelOutputShutdownException>(cause);
            }
            else
            {
                Assert.IsAssignableFrom<ClosedChannelException>(cause);
            }

            await quicChannel.CloseAsync(cancellationToken);

            // Wait till the client was closed
            await quicChannel.CloseFuture().WaitAsync(cancellationToken);
            creationHandler.AssertState();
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
    public async Task TestCloseBeforeEndOfInputReturnsFlowControlCredit(IExecutor executor)
    {
        await VerifyFlowControlCreditAfterEarlyClose(executor, false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCloseOutsideOfReadBeforeEndOfInputReturnsFlowControlCredit(IExecutor executor)
    {
        await VerifyFlowControlCreditAfterEarlyClose(executor, true, TestContext.Current.CancellationToken);
    }

    private static async Task VerifyFlowControlCreditAfterEarlyClose(IExecutor executor, bool closeOutsideRead,
                                                                    CancellationToken cancellationToken)
    {
        const int Window = 64 * 1024;
        // The response exceeds both receive windows.
        const int ResponseSize = 2 * Window;
        TimeSpan responseTimeout = TimeSpan.FromSeconds(5);
        IChannel server = null;
        IChannel channel = null;

        try
        {
            ResponseWriter responseWriter = new ResponseWriter(ResponseSize);
            server = await QuicTestUtils.NewServer(executor, new ChannelInboundHandlerAdapter(), responseWriter);
            channel = await QuicTestUtils.NewClient(QuicTestUtils.NewQuicClientBuilder(executor)
                    .InitialMaxData(Window)
                    .InitialMaxStreamDataBidirectionalLocal(Window));

            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(new ChannelInboundHandlerAdapter())
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(server.LocalAddress())
                    .ConnectAsync(cancellationToken);

            FirstResponseHandler firstResponse = new FirstResponseHandler(closeOutsideRead);
            IQuicStreamChannel cancelled = await quicChannel.CreateStreamAsync(QuicStreamType.BIDIRECTIONAL,
                    firstResponse);
            await WriteRequest(cancelled, cancellationToken);

            int firstRead = await firstResponse.FirstRead().WaitAsync(responseTimeout, cancellationToken);
            Assert.InRange(firstRead, 1, ResponseSize - 1);

            if (closeOutsideRead)
            {
                await cancelled.CloseAsync(cancellationToken);

                // MsQuic can complete a buffered write before the peer receives it.
                Assert.Null(await responseWriter.FirstWrite().WaitAsync(responseTimeout, cancellationToken));
            }
            else
            {
                await cancelled.CloseFuture().WaitAsync(cancellationToken);
            }

            CompleteResponseHandler completeResponse = new CompleteResponseHandler();
            IQuicStreamChannel stream = await quicChannel.CreateStreamAsync(QuicStreamType.BIDIRECTIONAL,
                    completeResponse);
            await WriteRequest(stream, cancellationToken);

            int received = await completeResponse.EndOfInput().WaitAsync(responseTimeout, cancellationToken);
            Assert.Equal(ResponseSize, received);

            await stream.CloseFuture().WaitAsync(cancellationToken);
            await quicChannel.CloseAsync(cancellationToken);
        }
        finally
        {
            await QuicTestUtils.CloseIfNotNull(channel);
            await QuicTestUtils.CloseIfNotNull(server);

            Shutdown(executor);
        }
    }

    private static async Task WriteRequest(IQuicStreamChannel stream, CancellationToken cancellationToken)
    {
        await stream.WriteAndFlushAsync(Unpooled.DirectBuffer(8).WriteZero(8), cancellationToken);
        await stream.ShutdownOutputAsync().WaitAsync(cancellationToken);
    }

    private sealed class ResponseWriter : ChannelInboundHandlerAdapter
    {
        private readonly int _responseSize;
        private readonly TaskCompletionSource<Exception> _firstWrite =
                new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ResponseWriter(int responseSize)
        {
            _responseSize = responseSize;
        }

        internal Task<Exception> FirstWrite()
        {
            return _firstWrite.Task;
        }

        public override bool IsSharable()
        {
            return true;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                _ = WriteResponse(ctx);
            }

            ctx.FireUserEventTriggered(evt);
        }

        private async Task WriteResponse(IChannelHandlerContext ctx)
        {
            Exception error = await Cause(ctx.WriteAndFlushAsync(Unpooled.DirectBuffer(_responseSize)
                    .WriteZero(_responseSize)));
            _firstWrite.TrySetResult(error);

            await ((IQuicStreamChannel) ctx.Channel()).ShutdownOutputAsync();
        }
    }

    private sealed class FirstResponseHandler : ChannelInboundHandlerAdapter
    {
        private readonly bool _closeOutsideRead;
        private readonly TaskCompletionSource<int> _firstRead =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal FirstResponseHandler(bool closeOutsideRead)
        {
            _closeOutsideRead = closeOutsideRead;
        }

        internal Task<int> FirstRead()
        {
            return _firstRead.Task;
        }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            if (_closeOutsideRead)
            {
                ctx.Channel().Config().SetAutoRead(false);
            }
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            if (_closeOutsideRead)
            {
                ctx.Read();
            }

            ctx.FireChannelActive();
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            int count = ((ByteBuf) msg).ReadableBytes();
            ReferenceCountUtil.Release(msg);

            if (!_closeOutsideRead)
            {
                _ = ctx.CloseAsync();
            }

            _firstRead.TrySetResult(count);
        }
    }

    private sealed class CompleteResponseHandler : ChannelInboundHandlerAdapter
    {
        private readonly TaskCompletionSource<int> _endOfInput =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _received;

        internal Task<int> EndOfInput()
        {
            return _endOfInput.Task;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            _received += ((ByteBuf) msg).ReadableBytes();
            ReferenceCountUtil.Release(msg);
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                _endOfInput.TrySetResult(_received);
            }

            ctx.FireUserEventTriggered(evt);
        }
    }

    private sealed class StreamCreationAndTearDownHandler : QuicChannelValidationHandler
    {
        private readonly QuicStreamType type;
        private readonly bool halfClose;
        private readonly TaskCompletionSource<IChannel> streamPromise;

        internal StreamCreationAndTearDownHandler(QuicStreamType type, bool halfClose,
                                                  TaskCompletionSource<IChannel> streamPromise)
        {
            this.type = type;
            this.halfClose = halfClose;
            this.streamPromise = streamPromise;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            base.ChannelActive(ctx);
            IQuicChannel channel = (IQuicChannel) ctx.Channel();
            _ = channel.CreateStreamAsync(type, new TearDownHandler(halfClose, streamPromise));
        }
    }

    // The anonymous stream handler of StreamCreationAndTearDownHandler.
    private sealed class TearDownHandler : ChannelInboundHandlerAdapter
    {
        private readonly bool halfClose;
        private readonly TaskCompletionSource<IChannel> streamPromise;

        internal TearDownHandler(bool halfClose, TaskCompletionSource<IChannel> streamPromise)
        {
            this.halfClose = halfClose;
            this.streamPromise = streamPromise;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Task future;

            if (halfClose)
            {
                future = ((IQuicStreamChannel) ctx.Channel()).ShutdownOutputAsync();
            }
            else
            {
                future = ctx.Channel().CloseAsync();
            }

            _ = future.ContinueWith(f =>
            {
                _ = ctx.Channel().WriteAndFlushAsync("Unsupported message").ContinueWith(wf =>
                {
                    streamPromise.TrySetException(wf.Exception?.InnerException ??
                            new InvalidOperationException("The write did not fail"));
                }, TaskContinuationOptions.ExecuteSynchronously);
            }, TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    private sealed class StreamCreationHandler : QuicChannelValidationHandler
    {
        private readonly QuicStreamType type;
        private readonly bool halfClose;
        private readonly TaskCompletionSource<IChannel> streamPromise;

        internal StreamCreationHandler(QuicStreamType type, bool halfClose, TaskCompletionSource<IChannel> streamPromise)
        {
            this.type = type;
            this.halfClose = halfClose;
            this.streamPromise = streamPromise;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            base.ChannelActive(ctx);
            IQuicChannel channel = (IQuicChannel) ctx.Channel();
            _ = channel.CreateStreamAsync(type, new WriteAndCloseHandler(halfClose, streamPromise));
        }
    }

    // The anonymous stream handler of StreamCreationHandler.
    private sealed class WriteAndCloseHandler : ChannelInboundHandlerAdapter
    {
        private readonly bool halfClose;
        private readonly TaskCompletionSource<IChannel> streamPromise;

        internal WriteAndCloseHandler(bool halfClose, TaskCompletionSource<IChannel> streamPromise)
        {
            this.halfClose = halfClose;
            this.streamPromise = streamPromise;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            streamPromise.TrySetResult(ctx.Channel());
            // Do the write and close the channel
            IQuicStreamChannel stream = (IQuicStreamChannel) ctx.Channel();
            _ = ctx.WriteAndFlushAsync(Unpooled.Buffer().WriteZero(8))
                    .ContinueWith(_ => halfClose
                            ? stream.ShutdownOutputAsync()
                            : stream.CloseAsync(), TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    private sealed class StreamHandler : ChannelInboundHandlerAdapter
    {

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == ChannelInputShutdownReadComplete.INSTANCE)
            {
                // Received a FIN
                ctx.CloseAsync();
            }
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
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
