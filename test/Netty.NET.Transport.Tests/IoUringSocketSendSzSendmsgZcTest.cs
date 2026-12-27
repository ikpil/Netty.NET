/*
 * Copyright 2025 The Netty Project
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
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.IoUringRefCntZeroAwaiter;

namespace Netty.NET.Transport.Tests;

public class IoUringSocketSendSzSendmsgZcTest : AbstractClientSocketTest
{
    protected override List<TestsuitePermutation.IBootstrapFactory<Bootstrap>> NewFactories()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        return IoUringSocketTestPermutation.INSTANCE.ClientSocketIoUringOnly();
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendZc()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, false, Close.NONE, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendmsgZc()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, true, Close.NONE, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendZcWhenRemoteClose()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, false, Close.REMOTE, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendmsgZcWhenRemoteClose()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, true, Close.REMOTE, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendZcWhenLocalClose()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, false, Close.LOCAL, token));
    }

    [Fact(Timeout = 30000)]
    public async Task TestBufferLifecycleCorrectlyHandledUsingSendmsgZcWhenLocalClose()
    {
        var token = TestContext.Current.CancellationToken;
        await Run(TestContext.Current, cb => TestBufferLifecycleCorrectlyHandled(cb, true, Close.LOCAL, token));
    }

    private enum Close
    {
        REMOTE,
        LOCAL,
        NONE
    }

    private static async Task TestBufferLifecycleCorrectlyHandled(Bootstrap cb, bool multiple, Close remoteClose,
            CancellationToken cancellationToken)
    {
        cb.Handler(new ChannelInboundHandlerAdapter());
        cb.Option(IoUringChannelOption.IO_URING_WRITE_ZERO_COPY_THRESHOLD, 0);
        if (remoteClose == Close.LOCAL)
        {
            cb.Option(new IntegerUnixChannelOption("TCP_USER_TIMEOUT", 6, 18), 1000);
        }

        using var serverSocket = new TcpListener(IPAddress.Any, 0);
        serverSocket.Start();
        Task<IChannel> future = cb.ConnectAsync(serverSocket.LocalEndpoint, cancellationToken);

        // Accept without reading so the notification cannot release the payload yet.
        using Socket socket = await serverSocket.AcceptSocketAsync(cancellationToken);
        IChannel channel = await future;
        try
        {
            int numBuffers = multiple ? 2 : 1;
            int bufferSize = 1024 * 1024;
            ByteBuf buffer = channel.Alloc().Buffer(bufferSize);
            buffer.WriterIndex(buffer.Capacity());
            Task first = multiple ? channel.WriteAsync(buffer.ReadRetainedSlice(buffer.ReadableBytes() / 2)) :
                    Task.CompletedTask;
            await Task.WhenAll(first, channel.WriteAndFlushAsync(buffer)).WaitAsync(cancellationToken);

            // The primary CQE must leave the zero-copy references alive until IORING_CQE_F_NOTIF.
            Assert.Equal(numBuffers, buffer.RefCnt());

            switch (remoteClose)
            {
                case Close.REMOTE:
                    socket.Close();
                    break;
                case Close.LOCAL:
                    await channel.CloseAsync();
                    break;
                case Close.NONE:
                    using (var stream = new NetworkStream(socket, ownsSocket: true))
                    {
                        byte[] bytes = new byte[64 * 1024];
                        while (bufferSize != 0)
                        {
                            int read = await stream.ReadAsync(bytes.AsMemory(0, Math.Min(bufferSize, bytes.Length)),
                                    cancellationToken);
                            if (read == 0)
                            {
                                break;
                            }

                            bufferSize -= read;
                        }
                    }

                    break;
            }

            Assert.True(await AwaitRefCntZero(channel, buffer, TimeSpan.FromSeconds(5)),
                    "zero-copy buffer was not released in time");
        }
        finally
        {
            await channel.CloseAsync();
        }
    }
}
