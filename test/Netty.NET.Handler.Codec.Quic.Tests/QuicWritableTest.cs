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
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class QuicWritableTest : AbstractQuicTest
{
    private const int ResponseSize = 64 * 1024;

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCorrectlyHandleWritabilityReadRequestedInReadComplete(IExecutor executor)
    {
        await TestCorrectlyHandleWritability(executor, true, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = TIMEOUT)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestCorrectlyHandleWritabilityReadRequestedInRead(IExecutor executor)
    {
        await TestCorrectlyHandleWritability(executor, false, TestContext.Current.CancellationToken);
    }

    private static async Task TestCorrectlyHandleWritability(IExecutor executor, bool readInComplete,
                                                             CancellationToken cancellationToken)
    {
        IChannel server = null;
        IChannel channel = null;

        try
        {
            QuicChannelValidationHandler serverHandler = new QuicChannelValidationHandler();
            ServerStreamHandler sender = new ServerStreamHandler();
            server = await QuicTestUtils.NewServer(
                    QuicTestUtils.NewQuicServerBuilder(executor).InitialMaxStreamsBidirectional(5000),
                    InsecureQuicTokenHandler.INSTANCE, serverHandler, sender);
            channel = await QuicTestUtils.NewClient(QuicTestUtils.NewQuicClientBuilder(executor)
                    .InitialMaxStreamDataBidirectionalLocal(ResponseSize / 4));

            QuicChannelValidationHandler clientHandler = new QuicChannelValidationHandler();
            IQuicChannel quicChannel = await QuicTestUtils.NewQuicChannelBootstrap(channel)
                    .Handler(clientHandler)
                    .StreamHandler(new ChannelInboundHandlerAdapter())
                    .RemoteAddress(server.LocalAddress())
                    .ConnectAsync(cancellationToken);

            ClientStreamHandler receiver = new ClientStreamHandler(readInComplete);
            IQuicStreamChannel stream = await quicChannel.CreateStreamAsync(
                    QuicStreamType.BIDIRECTIONAL, receiver, cancellationToken);
            await receiver.RequestWrite().WaitAsync(cancellationToken);
            Task write = await sender.ResponseWrite().WaitAsync(cancellationToken);
            Assert.Equal(0, receiver.BytesRead());

            // MsQuic can complete a buffered write before the client requests a read.
            stream.Read();

            await write.WaitAsync(cancellationToken);
            await stream.CloseFuture().WaitAsync(cancellationToken);
            await quicChannel.CloseAsync(cancellationToken);

            Assert.Equal(ResponseSize, receiver.BytesRead());
            Assert.True(receiver.ReadRequests() > 0);
            Assert.Null(sender.Cause());
            Assert.Null(receiver.Cause());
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

    private sealed class ServerStreamHandler : ChannelInboundHandlerAdapter
    {
        private readonly TaskCompletionSource<Task> _responseWrite =
                new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception _cause;
        private int _requestBytes;

        public override bool IsSharable()
        {
            return true;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ByteBuf buffer = (ByteBuf) msg;
            _requestBytes += buffer.ReadableBytes();
            buffer.Release();

            if (_requestBytes == sizeof(long))
            {
                Task write = ctx.WriteAndFlushAsync(ctx.Alloc().Buffer(ResponseSize).WriteZero(ResponseSize));
                _responseWrite.TrySetResult(write);
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Volatile.Write(ref _cause, cause);
            _responseWrite.TrySetException(cause);
        }

        internal Task<Task> ResponseWrite()
        {
            return _responseWrite.Task;
        }

        internal Exception Cause()
        {
            return Volatile.Read(ref _cause);
        }
    }

    private sealed class ClientStreamHandler : ChannelInboundHandlerAdapter
    {
        private readonly bool _readInComplete;
        private readonly TaskCompletionSource<Task> _requestWrite =
                new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception _cause;
        private int _bytesRead;
        private int _readRequests;

        internal ClientStreamHandler(bool readInComplete)
        {
            _readInComplete = readInComplete;
        }

        public override void ChannelRegistered(IChannelHandlerContext ctx)
        {
            ctx.Channel().Config().SetAutoRead(false);
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            _requestWrite.TrySetResult(ctx.WriteAndFlushAsync(ctx.Alloc().Buffer(sizeof(long)).WriteLong(8)));
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ByteBuf buffer = (ByteBuf) msg;
            int bytesRead = Interlocked.Add(ref _bytesRead, buffer.ReadableBytes());
            buffer.Release();

            if (bytesRead >= ResponseSize)
            {
                _ = ctx.CloseAsync();
            }
            else if (!_readInComplete)
            {
                _readRequests++;
                ctx.Read();
            }
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            if (_readInComplete && _bytesRead < ResponseSize)
            {
                _readRequests++;
                ctx.Read();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Volatile.Write(ref _cause, cause);
            _requestWrite.TrySetException(cause);
            _ = ctx.CloseAsync();
        }

        internal Task RequestWrite()
        {
            return _requestWrite.Task.Unwrap();
        }

        internal int BytesRead()
        {
            return Volatile.Read(ref _bytesRead);
        }

        internal int ReadRequests()
        {
            return _readRequests;
        }

        internal Exception Cause()
        {
            return Volatile.Read(ref _cause);
        }
    }
}
