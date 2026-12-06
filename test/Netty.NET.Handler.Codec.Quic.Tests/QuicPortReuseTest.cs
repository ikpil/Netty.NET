/*
 * Copyright 2024 The Netty Project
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

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class QuicPortReuseTest : AbstractQuicTest
{
    [Theory(Timeout = 100000)]
    [MemberData(nameof(NewSslTaskExecutors), DisableDiscoveryEnumeration = true)]
    public async Task TestReusePortSingleBindFallback(IExecutor executor)
    {
        const int numBytes = 1000;
        const int numConnects = 16;
        const int expectedBytes = numConnects * numBytes;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ByteCountingHandler reader = new ByteCountingHandler();
        List<IQuicChannel> connections = new List<IQuicChannel>(numConnects);
        IChannel server = null;
        IChannel client = null;

        try
        {
            // System.Net.Quic owns the socket and cannot expose SO_REUSEPORT to the bootstrap.
            server = await QuicTestUtils.NewServer(executor, QuicTestUtils.NOOP_HANDLER, reader);
            client = await QuicTestUtils.NewClient(executor);
            QuicChannelBootstrap bootstrap = QuicTestUtils.NewQuicChannelBootstrap(client)
                .Handler(QuicTestUtils.NOOP_HANDLER)
                .StreamHandler(QuicTestUtils.NOOP_HANDLER)
                .RemoteAddress(server.LocalAddress());

            for (int i = 0; i < numConnects; i++)
            {
                connections.Add(await bootstrap.ConnectAsync(cancellationToken));
            }

            await Task.WhenAll(connections.Select(connection => WriteAndClose(connection, numBytes, cancellationToken)));

            while (reader.BytesRead() < expectedBytes)
            {
                await Task.Delay(100, cancellationToken);
            }

            Assert.Equal(expectedBytes, reader.BytesRead());

            foreach (IQuicChannel connection in connections)
            {
                await connection.CloseAsync(cancellationToken);
            }
        }
        finally
        {
            try
            {
                await Task.WhenAll(QuicTestUtils.CloseIfNotNull(server), QuicTestUtils.CloseIfNotNull(client));
            }
            finally
            {
                Shutdown(executor);
            }
        }
    }

    private static async Task WriteAndClose(IQuicChannel connection, int numBytes, CancellationToken cancellationToken)
    {
        IQuicStreamChannel stream = await connection.CreateStreamAsync(
            QuicStreamType.BIDIRECTIONAL, QuicTestUtils.NOOP_HANDLER, cancellationToken);

        try
        {
            await stream.WriteAndFlushAsync(Unpooled.DirectBuffer(numBytes).WriteZero(numBytes), cancellationToken);
        }
        finally
        {
            await stream.CloseAsync(CancellationToken.None);
        }
    }

    private sealed class ByteCountingHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        private int _bytesRead;

        public override bool IsSharable()
        {
            return true;
        }

        internal int BytesRead()
        {
            return Volatile.Read(ref _bytesRead);
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf message)
        {
            Interlocked.Add(ref _bytesRead, message.ReadableBytes());
        }
    }
}
