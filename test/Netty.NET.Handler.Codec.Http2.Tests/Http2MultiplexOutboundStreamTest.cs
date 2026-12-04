/*
 * Copyright 2016 The Netty Project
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
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class Http2MultiplexOutboundStreamTest : IAsyncLifetime
{
    private readonly IEventLoopGroup _group = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());
    private readonly LastInboundHandler _serverInbound = new SharableLastInboundHandler();
    private IChannel _server;
    private IChannel _serverConnection;
    private IChannel _client;

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var serverReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverAddress = new LocalAddress(Guid.NewGuid().ToString("N"));
        _server = await new ServerBootstrap()
            .Channel<LocalServerChannel>()
            .Group(_group)
            .ChildHandler(new ActionChannelInitializer<IChannel>(connection =>
            {
                _serverConnection = connection;
                var streamInitializer = new ActionChannelInitializer<IChannel>(stream =>
                {
                    stream.Pipeline().AddLast(new WritableStreamHandler(), _serverInbound);
                });
                connection.Pipeline().AddLast(Http2FrameCodecBuilder.ForServer().Build(),
                    new Http2MultiplexHandler(streamInitializer));
                serverReady.SetResult();
            }))
            .BindAsync(serverAddress, cancellationToken);

        _client = await new Bootstrap()
            .Channel<LocalChannel>()
            .Group(_group)
            .Handler(new ActionChannelInitializer<IChannel>(connection =>
            {
                var streamInitializer = new ActionChannelInitializer<IChannel>(_ =>
                {
                    Assert.Fail("The inbound initializer must not run for outbound streams.");
                });
                connection.Pipeline().AddLast(Http2FrameCodecBuilder.ForClient().Build(),
                    new Http2MultiplexHandler(streamInitializer));
            }))
            .ConnectAsync(serverAddress, cancellationToken);
        await serverReady.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Task.WhenAll(
                _client?.CloseAsync() ?? Task.CompletedTask,
                _serverConnection?.CloseAsync() ?? Task.CompletedTask,
                _server?.CloseAsync() ?? Task.CompletedTask);
        }
        finally
        {
            await _group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
            _serverInbound.FinishAndReleaseAll();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task MultipleOutboundStreams()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        IHttp2StreamChannel childChannel1 = await NewOutboundStream();
        Assert.True(childChannel1.IsActive());
        Assert.False(Http2CodecUtil.IsStreamIdValid(childChannel1.Stream().Id()));
        IHttp2StreamChannel childChannel2 = await NewOutboundStream();
        Assert.True(childChannel2.IsActive());
        Assert.False(Http2CodecUtil.IsStreamIdValid(childChannel2.Stream().Id()));

        await childChannel2.WriteAndFlushAsync(new DefaultHttp2HeadersFrame(new DefaultHttp2Headers()), cancellationToken);
        await childChannel1.WriteAndFlushAsync(new DefaultHttp2HeadersFrame(new DefaultHttp2Headers()), cancellationToken);

        IHttp2HeadersFrame headersFrame2 = await ReadServerFrame<IHttp2HeadersFrame>();
        Assert.Equal(3, headersFrame2.Stream().Id());
        IHttp2HeadersFrame headersFrame1 = await ReadServerFrame<IHttp2HeadersFrame>();
        Assert.Equal(5, headersFrame1.Stream().Id());
        Assert.Equal(3, childChannel2.Stream().Id());
        Assert.Equal(5, childChannel1.Stream().Id());

        await childChannel1.CloseAsync(cancellationToken);
        await childChannel2.CloseAsync(cancellationToken);
    }

    [Fact(Timeout = 10000)]
    public async Task CreateOutboundStream()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        IHttp2StreamChannel childChannel = await NewOutboundStream();
        Assert.True(childChannel.IsRegistered());
        Assert.True(childChannel.IsActive());

        var headers = new DefaultHttp2Headers();
        await childChannel.WriteAndFlushAsync(new DefaultHttp2HeadersFrame(headers), cancellationToken);
        ByteBuf data = Unpooled.Buffer(100).WriteZero(100);

        try
        {
            await childChannel.WriteAndFlushAsync(new DefaultHttp2DataFrame(data.RetainedDuplicate(), true),
                cancellationToken);

            IHttp2HeadersFrame headersFrame = await ReadServerFrame<IHttp2HeadersFrame>();
            Assert.Equal(3, headersFrame.Stream().Id());
            Assert.Equal(headers, headersFrame.Headers());

            IHttp2DataFrame dataFrame = await ReadServerFrame<IHttp2DataFrame>();
            try
            {
                Assert.Equal(3, dataFrame.Stream().Id());
                Assert.Equal(data, dataFrame.Content());
                Assert.True(dataFrame.IsEndStream());
            }
            finally
            {
                dataFrame.Release();
            }

            await childChannel.CloseAsync(cancellationToken);

            IHttp2ResetFrame resetFrame = await ReadServerFrame<IHttp2ResetFrame>();
            Assert.Equal(3, resetFrame.Stream().Id());
        }
        finally
        {
            data.Release();
        }
    }

    private Task<IHttp2StreamChannel> NewOutboundStream()
    {
        return new Http2StreamChannelBootstrap(_client).Handler(new TestChannelInitializer()).OpenAsync();
    }

    private async Task<T> ReadServerFrame<T>() where T : class
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        while (true)
        {
            _serverInbound.CheckException();
            object message = _serverInbound.ReadInboundMessageOrUserEvent<object>();
            if (message is T frame)
            {
                return frame;
            }

            if (message != null)
            {
                try
                {
                    return Assert.IsAssignableFrom<T>(message);
                }
                finally
                {
                    ReferenceCountUtil.Release(message);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
        }
    }

    [Sharable]
    private sealed class SharableLastInboundHandler : LastInboundHandler
    {
        public override void ChannelActive(IChannelHandlerContext context)
        {
            context.FireChannelActive();
        }

        public override void ChannelInactive(IChannelHandlerContext context)
        {
            context.FireChannelInactive();
        }
    }

    private sealed class WritableStreamHandler : ChannelInboundHandlerAdapter
    {
        private bool _writable;

        public override void ChannelActive(IChannelHandlerContext context)
        {
            _writable |= context.Channel().IsWritable();
            base.ChannelActive(context);
        }

        public override void ChannelWritabilityChanged(IChannelHandlerContext context)
        {
            _writable |= context.Channel().IsWritable();
            base.ChannelWritabilityChanged(context);
        }

        public override void ChannelInactive(IChannelHandlerContext context)
        {
            Assert.True(_writable);
            base.ChannelInactive(context);
        }
    }
}
