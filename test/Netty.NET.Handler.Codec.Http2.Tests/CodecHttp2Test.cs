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

using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Codec.Http;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class CodecHttp2Test
{
    [Fact]
    public async Task SmokeTest()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var eventLoopGroup = new MultiThreadIoEventLoopGroup(2, NioIoHandler.NewFactory());
        IChannel server = null;
        IChannel client = null;

        try
        {
            server = await new ServerBootstrap()
                .Group(eventLoopGroup)
                .Channel<NioServerSocketChannel>()
                .ChildHandler(new ActionChannelInitializer<IChannel>(channel =>
                {
                    channel.Pipeline().AddLast(Http2FrameCodecBuilder.ForServer().Build(), new ServerHandler());
                }))
                .BindAsync(NetUtil.LOCALHOST, 0, cancellationToken);

            var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            client = await new Bootstrap()
                .Group(eventLoopGroup)
                .Channel<NioSocketChannel>()
                .Handler(new ActionChannelInitializer<IChannel>(channel =>
                {
                    var connection = new DefaultHttp2Connection(false);
                    var listener = new ClientEventHandler(connection, response);
                    Http2ConnectionHandler connectionHandler = new Http2ConnectionHandlerBuilder()
                        .FrameListener(new DelegatingDecompressorFrameListener(connection, listener, 0))
                        .Connection(connection)
                        .Build();

                    channel.Pipeline().AddLast(connectionHandler);
                }))
                .ConnectAsync(server.LocalAddress(), cancellationToken);

            Assert.Equal("Hello World", await response.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken));
        }
        finally
        {
            try
            {
                if (server != null)
                {
                    await server.CloseAsync(CancellationToken.None);
                }

                if (client != null)
                {
                    await client.CloseAsync(CancellationToken.None);
                }
            }
            finally
            {
                await eventLoopGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
            }
        }
    }

    private sealed class ServerHandler : ChannelDuplexHandler
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            if (msg is IHttp2HeadersFrame streamFrame)
            {
                if (streamFrame.IsEndStream())
                {
                    ByteBuf body = ctx.Alloc().Buffer();
                    body.WriteCharSequence("Hello World", Encoding.UTF8);
                    IHttp2Headers headers = new DefaultHttp2Headers().Status(HttpResponseStatus.OK.CodeAsText());
                    IHttp2FrameStream stream = streamFrame.Stream();
                    _ = ctx.WriteAsync(new DefaultHttp2HeadersFrame(headers).Stream(stream));
                    _ = ctx.WriteAsync(new DefaultHttp2DataFrame(body, true).Stream(stream));
                }
            }
            else
            {
                base.ChannelRead(ctx, msg);
            }
        }
    }

    private sealed class ClientEventHandler(IHttp2Connection connection, TaskCompletionSource<string> response)
        : Http2EventAdapter
    {
        public override void OnSettingsRead(IChannelHandlerContext ctx, Http2Settings settings)
        {
            connection.Local().CreateStream(1, false);
            IHttp2Headers headers = new DefaultHttp2Headers()
                .Method(AsciiString.Cached("GET"))
                .Path(AsciiString.Cached("/"))
                .Scheme(AsciiString.Cached("http"));

            var handler = (Http2ConnectionHandler)ctx.Handler();
            _ = handler.Encoder().WriteHeadersAsync(ctx, 1, headers, 0, true, Http2CodecUtil.NewPromise());
        }

        public override int OnDataRead(IChannelHandlerContext ctx, int streamId, ByteBuf data, int padding,
            bool endOfStream)
        {
            if (endOfStream)
            {
                response.TrySetResult(data.ToString(Encoding.UTF8));
            }

            return base.OnDataRead(ctx, streamId, data, padding, endOfStream);
        }
    }
}
