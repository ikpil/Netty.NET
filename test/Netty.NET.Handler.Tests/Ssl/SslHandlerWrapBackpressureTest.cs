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
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Local;

namespace Netty.NET.Handler.Tests.Ssl;

public class SslHandlerWrapBackpressureTest
{
    private const int HighWaterMark = 32 * 1024;
    // The wrap that crosses the high water mark can add one more TLS record.
    private const int MaxHeldBytes = HighWaterMark + 16 * 1024 + 1024;
    private const int DataLength = 1024 * 1024;

    [Fact(Timeout = 30000)]
    public async Task TestWrapIsSuspendedUntilEncryptedDataIsWritten()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using Peers peers = new Peers();
        byte[] data = NewData();
        Task first = peers.Client.WriteAndFlushAsync(
                Unpooled.WrappedBuffer(data.AsMemory(0, DataLength / 2)), cancellationToken);

        int heldBytes = peers.Holder.HeldBytes;
        Assert.True(peers.Client.OutboundBuffer().TotalPendingWriteBytes() - heldBytes > HighWaterMark);
        Assert.InRange(heldBytes, 1, MaxHeldBytes);

        Task second = peers.Client.WriteAndFlushAsync(
                Unpooled.WrappedBuffer(data.AsMemory(DataLength / 2)), cancellationToken);
        Assert.Equal(heldBytes, peers.Holder.HeldBytes);

        int rounds = 0;
        while (!second.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.InRange(peers.Holder.HeldBytes, 1, MaxHeldBytes);
            peers.Holder.Release();
            peers.Client.RunPendingTasks();
            rounds++;
        }

        await first.WaitAsync(cancellationToken);
        await second.WaitAsync(cancellationToken);
        Assert.True(rounds >= DataLength / MaxHeldBytes);
        peers.Client.CheckException();

        peers.TransferToServer();
        peers.AssertServerReceived(data);
    }

    [Fact(Timeout = 30000)]
    public async Task TestCloseOutboundWrapsSuspendedData()
    {
        await VerifyCloseWrapsSuspendedData(false, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 30000)]
    public async Task TestCloseWrapsSuspendedData()
    {
        await VerifyCloseWrapsSuspendedData(true, TestContext.Current.CancellationToken);
    }

    private static async Task VerifyCloseWrapsSuspendedData(bool closeChannel, CancellationToken cancellationToken)
    {
        using Peers peers = new Peers();
        byte[] data = NewData();
        Task write = peers.Client.WriteAndFlushAsync(Unpooled.WrappedBuffer(data), cancellationToken);
        Assert.InRange(peers.Holder.HeldBytes, 1, MaxHeldBytes);

        Task close = closeChannel
                ? peers.Client.CloseAsync(cancellationToken)
                : peers.ClientSslHandler.CloseOutboundAsync();
        Assert.True(peers.Holder.HeldBytes > DataLength);

        peers.Holder.Release();
        peers.Client.RunPendingTasks();
        await write.WaitAsync(cancellationToken);
        await close.WaitAsync(cancellationToken);

        peers.TransferToServer();
        peers.AssertServerReceived(data);
        Assert.True(peers.ServerSslHandler.SslCloseTask().IsCompletedSuccessfully);
    }

    [Fact(Timeout = 30000)]
    public async Task TestWrapIsResumedOnceLowWaterMarkIsReached()
    {
        const int LowWaterMark = 40 * 1024;
        const int TestHighWaterMark = 64 * 1024;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using Peers peers = new Peers();
        peers.Client.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(LowWaterMark, TestHighWaterMark));
        WriteHoldingHandler holder = new WriteHoldingHandler();
        peers.Client.Pipeline().Remove(peers.Holder);
        peers.Client.Pipeline().AddFirst(holder);

        try
        {
            byte[] data = NewData();
            Task write = peers.Client.WriteAndFlushAsync(Unpooled.WrappedBuffer(data), cancellationToken);
            Assert.InRange(holder.HeldBytes, TestHighWaterMark + 1,
                    TestHighWaterMark + MaxHeldBytes - HighWaterMark);

            int writes = holder.HeldBytesOnWrite.Count;
            while (holder.HeldBytesOnWrite.Count == writes)
            {
                await holder.ReleaseOldest().WaitAsync(cancellationToken);
                peers.Client.RunPendingTasks();
            }

            Assert.InRange(holder.HeldBytesOnWrite[writes], 1, LowWaterMark);

            while (!write.IsCompleted)
            {
                await holder.ReleaseOldest().WaitAsync(cancellationToken);
                peers.Client.RunPendingTasks();
            }

            await write.WaitAsync(cancellationToken);
            peers.TransferToServer();
            peers.AssertServerReceived(data);
        }
        finally
        {
            peers.Client.Pipeline().Remove(holder);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task TestFailedWriteFailsSuspendedData()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using Peers peers = new Peers();
        Task write = peers.Client.WriteAndFlushAsync(Unpooled.WrappedBuffer(NewData()), cancellationToken);
        int heldBytes = peers.Holder.HeldBytes;
        Assert.InRange(heldBytes, 1, MaxHeldBytes);

        // Start the outbound close below SslHandler to fail the pending transport writes.
        await peers.Client.Pipeline().Context(peers.Holder).CloseAsync(cancellationToken);
        peers.Client.RunPendingTasks();

        Exception cause = await Record.ExceptionAsync(() => write.WaitAsync(cancellationToken));
        Assert.IsAssignableFrom<ClosedChannelException>(cause);
        Assert.Equal(heldBytes, peers.Holder.HeldBytes);
    }

    [Fact(Timeout = 30000)]
    public async Task TestWrapIsSuspendedWhenSslHandlerUsesOtherExecutors()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (SslContext serverContext, SslContext clientContext) = NewContexts();
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());
        IEventExecutorGroup sslExecutor = new DefaultEventExecutorGroup(1);
        byte[] data = NewData();
        ByteBuf received = Unpooled.Buffer(data.Length);
        PlaintextReceiver receiver = new PlaintextReceiver(received, data.Length);
        MaxPendingWritesHandler maxPendingWrites = new MaxPendingWritesHandler();
        IChannel server = null;
        IChannel client = null;

        try
        {
            server = await new ServerBootstrap().Group(group).Channel<LocalServerChannel>()
                    .ChildHandler(new ActionChannelInitializer<IChannel>(ch =>
                    {
                        ch.Pipeline().AddLast(serverContext.NewHandler(ch.Alloc()), receiver);
                    }))
                    .BindAsync(LocalAddress.ANY, cancellationToken);
            client = await new Bootstrap().Group(group).Channel<LocalChannel>()
                    .Option(ChannelOption.WRITE_BUFFER_WATER_MARK,
                            new WriteBufferWaterMark(HighWaterMark / 2, HighWaterMark))
                    .Handler(new ActionChannelInitializer<IChannel>(ch =>
                    {
                        IChannelPipeline pipeline = ch.Pipeline();
                        pipeline.AddLast(maxPendingWrites);
                        pipeline.AddLast(sslExecutor, null, clientContext.NewHandler(ch.Alloc()));
                    }))
                    .ConnectAsync(server.LocalAddress(), cancellationToken);
            SslHandler handler = client.Pipeline().Get<SslHandler>();
            Assert.NotSame(client.EventLoop(), client.Pipeline().Context(handler).Executor());
            await handler.HandshakeTask().WaitAsync(cancellationToken);

            await client.WriteAndFlushAsync(Unpooled.WrappedBuffer(data), cancellationToken).WaitAsync(cancellationToken);
            await receiver.ReceivedAll().WaitAsync(cancellationToken);

            Assert.InRange(maxPendingWrites.MaxPendingBytes(), 1, MaxHeldBytes);
            Assert.Equal(data, ByteBufUtil.GetBytes(received));
        }
        finally
        {
            try
            {
                if (client != null)
                {
                    await client.CloseAsync();
                }

                if (server != null)
                {
                    await server.CloseAsync();
                }
            }
            finally
            {
                await Task.WhenAll(
                        group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5)),
                        sslExecutor.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5)));
                received.Release();
                ReferenceCountUtil.Release(clientContext);
                ReferenceCountUtil.Release(serverContext);
            }
        }
    }

    [Fact(Timeout = 30000)]
    public void TestStartTlsDoesNotWriteDataUnencryptedWhenPeerStartsHandshakeEarly()
    {
        (SslContext serverContext, SslContext clientContext) = NewContexts();
        SslHandler clientSslHandler = clientContext.NewHandler(UnpooledByteBufAllocator.Default);
        var server = new EmbeddedChannel(serverContext.NewHandler(UnpooledByteBufAllocator.Default, true));
        var client = new EmbeddedChannel(clientSslHandler);
        try
        {
            server.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(HighWaterMark / 2, HighWaterMark));
            byte[] data = NewData();

            // The peer starts TLS before the server flushes its first write.
            Task write = server.WriteAsync(Unpooled.WrappedBuffer(data), TestContext.Current.CancellationToken);
            Task handshake = clientSslHandler.HandshakeTask();
            for (int i = 0; i < 100 && !(handshake.IsCompleted && write.IsCompleted); i++)
            {
                Transfer(client, server);
                Transfer(server, client);
            }

            server.Flush();
            Transfer(server, client);
            Assert.True(write.IsCompletedSuccessfully, write.Exception?.ToString());
            AssertReceived(client, data);
        }
        finally
        {
            client.FinishAndReleaseAll();
            server.FinishAndReleaseAll();
            ReferenceCountUtil.Release(clientContext);
            ReferenceCountUtil.Release(serverContext);
        }
    }

    private static (SslContext Server, SslContext Client) NewContexts()
    {
        X509Bundle cert = new CertificateBuilder()
                .Rsa2048()
                .Subject("CN=localhost")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();
        SslContext serverContext = SslContextBuilder
                .ForServer((AsymmetricAlgorithm) cert.GetKeyPair(), cert.GetCertificate())
                .Build();
        SslContext clientContext = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .ServerName("localhost")
                .Build();
        return (serverContext, clientContext);
    }

    private static byte[] NewData()
    {
        byte[] data = new byte[DataLength];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte) i;
        }

        return data;
    }

    private static void Transfer(EmbeddedChannel from, EmbeddedChannel to)
    {
        for (ByteBuf buffer = from.ReadOutbound<ByteBuf>(); buffer != null; buffer = from.ReadOutbound<ByteBuf>())
        {
            to.WriteInbound(buffer);
        }
    }

    private static void AssertReceived(EmbeddedChannel channel, byte[] data)
    {
        ByteBuf received = Unpooled.Buffer(data.Length);
        try
        {
            for (ByteBuf buffer = channel.ReadInbound<ByteBuf>(); buffer != null;
                 buffer = channel.ReadInbound<ByteBuf>())
            {
                try
                {
                    received.WriteBytes(buffer);
                }
                finally
                {
                    buffer.Release();
                }
            }

            Assert.Equal(data, ByteBufUtil.GetBytes(received));
        }
        finally
        {
            received.Release();
        }
    }

    private sealed class Peers : IDisposable
    {
        private readonly SslContext _serverContext;
        private readonly SslContext _clientContext;
        private readonly EmbeddedChannel _server;

        internal EmbeddedChannel Client { get; }
        internal FlushHoldingHandler Holder { get; } = new FlushHoldingHandler();
        internal SslHandler ClientSslHandler { get; }
        internal SslHandler ServerSslHandler { get; }

        internal Peers()
        {
            (_serverContext, _clientContext) = NewContexts();
            ServerSslHandler = _serverContext.NewHandler(UnpooledByteBufAllocator.Default);
            ClientSslHandler = _clientContext.NewHandler(UnpooledByteBufAllocator.Default);
            Client = new EmbeddedChannel(ClientSslHandler);
            _server = new EmbeddedChannel(ServerSslHandler);

            try
            {
                Client.Config().SetWriteBufferWaterMark(new WriteBufferWaterMark(HighWaterMark / 2, HighWaterMark));
                Task clientHandshake = ClientSslHandler.HandshakeTask();
                Task serverHandshake = ServerSslHandler.HandshakeTask();

                for (int i = 0; i < 100 && !(clientHandshake.IsCompleted && serverHandshake.IsCompleted); i++)
                {
                    TransferToServer();
                    Transfer(_server, Client);
                }

                Assert.True(clientHandshake.IsCompletedSuccessfully, clientHandshake.Exception?.ToString());
                Assert.True(serverHandshake.IsCompletedSuccessfully, serverHandshake.Exception?.ToString());
                Client.Pipeline().AddFirst(Holder);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void TransferToServer()
        {
            Transfer(Client, _server);
        }

        internal void AssertServerReceived(byte[] data)
        {
            AssertReceived(_server, data);
        }

        public void Dispose()
        {
            try
            {
                if (Client.Pipeline().Context(Holder) != null)
                {
                    Client.Pipeline().Remove(Holder);
                }

                Client.FinishAndReleaseAll();
                _server.FinishAndReleaseAll();
            }
            finally
            {
                ReferenceCountUtil.Release(_clientContext);
                ReferenceCountUtil.Release(_serverContext);
            }
        }
    }

    private sealed class PlaintextReceiver : ChannelInboundHandlerAdapter
    {
        private readonly ByteBuf _received;
        private readonly int _expectedLength;
        private readonly TaskCompletionSource _receivedAll =
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        internal PlaintextReceiver(ByteBuf received, int expectedLength)
        {
            _received = received;
            _expectedLength = expectedLength;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ByteBuf buffer = (ByteBuf) msg;
            try
            {
                _received.WriteBytes(buffer);
            }
            finally
            {
                buffer.Release();
            }

            if (_received.ReadableBytes() >= _expectedLength)
            {
                _receivedAll.TrySetResult();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _receivedAll.TrySetException(cause);
            ctx.FireExceptionCaught(cause);
        }

        internal Task ReceivedAll()
        {
            return _receivedAll.Task;
        }
    }

    private sealed class MaxPendingWritesHandler : ChannelOutboundHandlerAdapter
    {
        private long _pendingBytes;
        private long _maxPendingBytes;

        public override async Task WriteAsync(IChannelHandlerContext ctx, object msg,
                                              CancellationToken cancellationToken)
        {
            int bytes = ((ByteBuf) msg).ReadableBytes();
            long pending = Interlocked.Add(ref _pendingBytes, bytes);
            Volatile.Write(ref _maxPendingBytes, Math.Max(_maxPendingBytes, pending));

            try
            {
                await ctx.WriteAsync(msg, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Add(ref _pendingBytes, -bytes);
            }
        }

        internal long MaxPendingBytes()
        {
            return Volatile.Read(ref _maxPendingBytes);
        }
    }

    private sealed class FlushHoldingHandler : ChannelOutboundHandlerAdapter
    {
        private IChannelHandlerContext _context;
        internal int HeldBytes { get; private set; }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            _context = ctx;
        }

        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken cancellationToken)
        {
            HeldBytes += ((ByteBuf) msg).ReadableBytes();
            return ctx.WriteAsync(msg, cancellationToken);
        }

        public override void Flush(IChannelHandlerContext ctx)
        {
            // Hold writes in the outbound buffer until Release.
        }

        internal void Release()
        {
            HeldBytes = 0;
            _context.Flush();
        }
    }

    private sealed class WriteHoldingHandler : ChannelOutboundHandlerAdapter
    {
        private readonly Queue<(ByteBuf Buffer, TaskCompletionSource Promise)> _writes =
                new Queue<(ByteBuf, TaskCompletionSource)>();
        private IChannelHandlerContext _context;
        internal List<int> HeldBytesOnWrite { get; } = new List<int>();
        internal int HeldBytes { get; private set; }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            _context = ctx;
        }

        public override void HandlerRemoved(IChannelHandlerContext ctx)
        {
            while (_writes.TryDequeue(out var write))
            {
                write.Buffer.Release();
                write.Promise.TrySetException(new ClosedChannelException());
            }
        }

        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken cancellationToken)
        {
            ByteBuf buffer = (ByteBuf) msg;
            TaskCompletionSource promise = new TaskCompletionSource();
            HeldBytesOnWrite.Add(HeldBytes);
            HeldBytes += buffer.ReadableBytes();
            _writes.Enqueue((buffer, promise));
            return promise.Task;
        }

        public override void Flush(IChannelHandlerContext ctx)
        {
            // Hold writes until ReleaseOldest forwards them.
        }

        internal async Task ReleaseOldest()
        {
            var (buffer, promise) = _writes.Dequeue();
            HeldBytes -= buffer.ReadableBytes();

            try
            {
                await _context.WriteAndFlushAsync(buffer);
                promise.TrySetResult();
            }
            catch (Exception cause)
            {
                promise.TrySetException(cause);
                throw;
            }
        }
    }
}
