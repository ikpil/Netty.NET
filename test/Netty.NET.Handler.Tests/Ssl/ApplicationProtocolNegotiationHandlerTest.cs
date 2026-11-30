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
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Codec;
using Netty.NET.Handler.Ssl;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Tests.Ssl;

public class ApplicationProtocolNegotiationHandlerTest
{

    [Fact]
    public void TestRemoveItselfIfNoSslHandlerPresent()
    {
        IChannelHandler alpnHandler = new FailingAlpnHandler();

        SslClientAuthenticationOptions engine = NewClientModeSSLEngine();
        // This test is mocked/simulated and doesn't go through full TLS handshake. Currently only JDK SSLEngineImpl
        // client mode will generate a close_notify.
        _ = engine;

        EmbeddedChannel channel = new EmbeddedChannel(alpnHandler);
        string msg = "msg";
        string msg2 = "msg2";

        Assert.True(channel.WriteInbound(msg));
        Assert.True(channel.WriteInbound(msg2));
        Assert.Null(channel.Pipeline().Context(alpnHandler));
        Assert.Equal(msg, channel.ReadInbound<string>());
        Assert.Equal(msg2, channel.ReadInbound<string>());

        Assert.False(channel.FinishAndReleaseAll());
    }

    [Fact]
    public void TestHandshakeFailure()
    {
        var alpnHandler = new RecordingAlpnHandler();

        EmbeddedChannel channel = new EmbeddedChannel(alpnHandler);
        AuthenticationException exception = new AuthenticationException("error");
        SslHandshakeCompletionEvent completionEvent = new SslHandshakeCompletionEvent(exception);
        channel.Pipeline().FireUserEventTriggered(completionEvent);
        channel.Pipeline().FireExceptionCaught(new DecoderException(exception));
        Assert.Equal(1, alpnHandler.FailureCount);
        Assert.Same(exception, alpnHandler.Cause);
        Assert.Null(channel.Pipeline().Context(alpnHandler));
        Assert.False(channel.FinishAndReleaseAll());
    }

    [Fact]
    public void TestHandshakeSuccess()
    {
        TestHandshakeSuccess0(false);
    }

    [Fact]
    public void TestHandshakeSuccessWithSslHandlerAddedLater()
    {
        TestHandshakeSuccess0(true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestHandshakeFailureEvent(bool timeout)
    {
        var alpnHandler = new RecordingAlpnHandler(closeOnFailure: true);
        var recorder = new HandshakeEventRecorder();
        var channel = new EmbeddedChannel(alpnHandler, recorder);
        Exception cause = timeout
            ? new SslHandshakeTimeoutException("timed out")
            : new ClosedChannelException();
        var completionEvent = new SslHandshakeCompletionEvent(cause);

        try
        {
            channel.Pipeline().FireUserEventTriggered(completionEvent);

            Assert.Equal(1, alpnHandler.FailureCount);
            Assert.Same(cause, alpnHandler.Cause);
            Assert.Same(completionEvent, recorder.CompletionEvent);
            Assert.False(channel.IsOpen());
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestHandshakeFailureCallbackThrows()
    {
        var callbackFailure = new Exception("handshake failure callback failed");
        var cause = new SslHandshakeTimeoutException("timed out");
        var completionEvent = new SslHandshakeCompletionEvent(cause);
        var alpnHandler = new ThrowingAlpnHandler(callbackFailure);
        var recorder = new HandshakeEventRecorder();
        var channel = new EmbeddedChannel(alpnHandler, recorder);

        try
        {
            channel.Pipeline().FireUserEventTriggered(completionEvent);

            Assert.Equal(1, recorder.EventCount);
            Assert.Same(completionEvent, recorder.CompletionEvent);
            Assert.Equal(1, alpnHandler.FailureCount);
            Assert.Same(cause, alpnHandler.Cause);
            Assert.Equal(1, recorder.ExceptionCount);
            Assert.Same(callbackFailure, recorder.Exception);
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestHandshakeTimeoutEventAndException(bool exceptionDuringEvent)
    {
        var cause = new SslHandshakeTimeoutException("timed out");
        var alpnHandler = new RecordingAlpnHandler();
        var recorder = new HandshakeEventRecorder(ctx =>
        {
            if (exceptionDuringEvent)
            {
                ctx.Pipeline().FireExceptionCaught(new DecoderException(cause));
            }
        });
        var channel = new EmbeddedChannel(alpnHandler, recorder);

        try
        {
            channel.Pipeline().FireUserEventTriggered(new SslHandshakeCompletionEvent(cause));
            Assert.Equal(1, alpnHandler.FailureCount);

            if (!exceptionDuringEvent)
            {
                channel.Pipeline().FireExceptionCaught(new DecoderException(cause));
            }

            Assert.Equal(1, alpnHandler.FailureCount);
            Assert.Same(cause, alpnHandler.Cause);
            Assert.Null(channel.Pipeline().Context(alpnHandler));
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestHandshakeTransportFailureUsesChannelInactive()
    {
        var writeFailure = new IOException("write failed");
        var writeFailureHandler = new WriteFailureHandler(writeFailure);
        var recorder = new HandshakeEventRecorder();
        var alpnHandler = new TransportFailureAlpnHandler();
        var channel = new EmbeddedChannel(writeFailureHandler, recorder, alpnHandler);

        try
        {
            channel.Pipeline().AddAfter(channel.Pipeline().Context(writeFailureHandler).Name(),
                    "ssl", new SslHandler(NewClientModeSSLEngine()));

            var eventCause = Assert.IsAssignableFrom<AuthenticationException>(recorder.CompletionEvent?.Cause());
            Assert.Same(writeFailure, eventCause.InnerException);
            Assert.IsAssignableFrom<ClosedChannelException>(alpnHandler.FirstFailure);
            Assert.False(channel.IsOpen());
        }
        finally
        {
            channel.FinishAndReleaseAll();
        }
    }

    private class RecordingAlpnHandler : ApplicationProtocolNegotiationHandler
    {
        private readonly bool closeOnFailure;

        internal RecordingAlpnHandler(bool closeOnFailure = false) : base(ApplicationProtocolNames.HTTP_1_1)
        {
            this.closeOnFailure = closeOnFailure;
        }

        public int FailureCount { get; private set; }
        public Exception Cause { get; private set; }

        protected override void ConfigurePipeline(IChannelHandlerContext ctx, string protocol)
        {
            Assert.Fail("Negotiation unexpectedly succeeded.");
        }

        protected override void HandshakeFailure(IChannelHandlerContext ctx, Exception cause)
        {
            FailureCount++;
            Cause = cause;
            if (closeOnFailure)
            {
                base.HandshakeFailure(ctx, cause);
            }
        }
    }

    private sealed class ThrowingAlpnHandler : RecordingAlpnHandler
    {
        private readonly Exception callbackFailure;

        internal ThrowingAlpnHandler(Exception callbackFailure)
        {
            this.callbackFailure = callbackFailure;
        }

        protected override void HandshakeFailure(IChannelHandlerContext ctx, Exception cause)
        {
            base.HandshakeFailure(ctx, cause);
            throw callbackFailure;
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            ctx.FireExceptionCaught(cause);
        }
    }

    private sealed class TransportFailureAlpnHandler : RecordingAlpnHandler
    {
        public Exception FirstFailure { get; private set; }

        protected override void HandshakeFailure(IChannelHandlerContext ctx, Exception cause)
        {
            FirstFailure ??= cause;
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            FirstFailure ??= new ClosedChannelException();
            base.ChannelInactive(ctx);
        }
    }

    private sealed class HandshakeEventRecorder : ChannelInboundHandlerAdapter
    {
        private readonly Action<IChannelHandlerContext> onHandshakeEvent;

        internal HandshakeEventRecorder(Action<IChannelHandlerContext> onHandshakeEvent = null)
        {
            this.onHandshakeEvent = onHandshakeEvent;
        }

        public int EventCount { get; private set; }
        public int ExceptionCount { get; private set; }
        public SslHandshakeCompletionEvent CompletionEvent { get; private set; }
        public Exception Exception { get; private set; }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent completionEvent)
            {
                EventCount++;
                CompletionEvent = completionEvent;
                onHandshakeEvent?.Invoke(ctx);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            ExceptionCount++;
            Exception = cause;
        }
    }

    private sealed class WriteFailureHandler : ChannelOutboundHandlerAdapter
    {
        private readonly IOException writeFailure;

        internal WriteFailureHandler(IOException writeFailure)
        {
            this.writeFailure = writeFailure;
        }

        public override Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken cancellationToken)
        {
            ReferenceCountUtil.Release(msg);
            return Task.FromException(writeFailure);
        }
    }

    private static void TestHandshakeSuccess0(bool addLater)
    {
        AtomicBoolean configureCalled = new AtomicBoolean(false);
        IChannelHandler alpnHandler = new ConfigureCalledAlpnHandler(configureCalled);

        SslClientAuthenticationOptions engine = NewClientModeSSLEngine();
        // This test is mocked/simulated and doesn't go through full TLS handshake. Currently only JDK SSLEngineImpl
        // client mode will generate a close_notify.

        EmbeddedChannel channel = new EmbeddedChannel();

        if (addLater)
        {
            channel.Pipeline().AddLast(alpnHandler);
            channel.Pipeline().AddFirst(new SslHandler(engine));
        }
        else
        {
            channel.Pipeline().AddLast(new SslHandler(engine));
            channel.Pipeline().AddLast(alpnHandler);
        }

        channel.Pipeline().FireUserEventTriggered(SslHandshakeCompletionEvent.SUCCESS);
        Assert.Null(channel.Pipeline().Context(alpnHandler));
        // Should produce the close_notify messages
        channel.ReleaseOutbound();
        _ = channel.CloseAsync();
        // CLR: SslStream writes close_notify only on an authenticated stream (ShutdownAsync: "Shuts down this
        // SslStream", https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream.shutdownasync?view=net-10.0),
        // and SslHandler.EngineCloseOutbound calls it only once the handshake succeeded; this simulated handshake never
        // completed, so the close writes the empty buffer that SslHandler writes for a close without engine output
        // (measured) where the JDK client engine wrote its close_notify alert.
        AssertEmptyCloseBuffer(channel.ReadOutbound<ByteBuf>());
        channel.FinishAndReleaseAll();
        Assert.True(configureCalled.Get());
    }

    [Fact]
    public void TestHandshakeSuccessButNoSslHandler()
    {
        IChannelHandler alpnHandler = new FailingAlpnHandler();
        EmbeddedChannel channel = new EmbeddedChannel(alpnHandler);
        channel.Pipeline().FireUserEventTriggered(SslHandshakeCompletionEvent.SUCCESS);
        Assert.Null(channel.Pipeline().Context(alpnHandler));
        Assert.Throws<InvalidOperationException>(() => channel.FinishAndReleaseAll());
    }

    [Fact]
    public void TestBufferMessagesUntilHandshakeComplete()
    {
        TestBufferMessagesUntilHandshakeComplete0(null);
    }

    [Fact]
    public void TestBufferMessagesUntilHandshakeCompleteWithClose()
    {
        TestBufferMessagesUntilHandshakeComplete0(new CloseConsumer());
    }

    [Fact]
    public void TestBufferMessagesUntilHandshakeCompleteWithInputShutdown()
    {
        TestBufferMessagesUntilHandshakeComplete0(new InputShutdownConsumer());
    }

    private void TestBufferMessagesUntilHandshakeComplete0(IConsumer<IChannelHandlerContext> pipelineConfigurator)
    {
        AtomicReference<byte[]> channelReadData = new AtomicReference<byte[]>();
        AtomicBoolean channelReadCompleteCalled = new AtomicBoolean(false);
        IChannelHandler alpnHandler = new BufferingAlpnHandler(channelReadData, channelReadCompleteCalled,
                pipelineConfigurator);

        SslClientAuthenticationOptions engine = NewClientModeSSLEngine();
        // This test is mocked/simulated and doesn't go through full TLS handshake. Currently only JDK SSLEngineImpl
        // client mode will generate a close_notify.

        byte[] someBytes = new byte[1024];

        EmbeddedChannel channel = new EmbeddedChannel(new SslHandler(engine), new SuccessBytesHandler(someBytes),
                alpnHandler);
        channel.Pipeline().FireUserEventTriggered(SslHandshakeCompletionEvent.SUCCESS);
        Assert.Null(channel.Pipeline().Context(alpnHandler));
        Assert.Equal(someBytes, channelReadData.Get());
        Assert.True(channelReadCompleteCalled.Get());
        Assert.Null(channel.ReadInbound());
        Assert.True(channel.FinishAndReleaseAll());
    }

    private interface IConsumer<T>
    {
        void Consume(T t);
    }

    private static SslClientAuthenticationOptions NewClientModeSSLEngine()
    {
        return new SslClientAuthenticationOptions();
    }

    private static void AssertEmptyCloseBuffer(ByteBuf closeBuffer)
    {
        Assert.NotNull(closeBuffer);

        try
        {
            Assert.False(closeBuffer.IsReadable());
        }
        finally
        {
            closeBuffer.Release();
        }
    }

    private sealed class FailingAlpnHandler : ApplicationProtocolNegotiationHandler
    {
        internal FailingAlpnHandler() : base(ApplicationProtocolNames.HTTP_1_1)
        {
        }

        protected override void ConfigurePipeline(IChannelHandlerContext ctx, string protocol)
        {
            Assert.Fail();
        }
    }

    private sealed class ConfigureCalledAlpnHandler : ApplicationProtocolNegotiationHandler
    {
        private readonly AtomicBoolean configureCalled;

        internal ConfigureCalledAlpnHandler(AtomicBoolean configureCalled) : base(ApplicationProtocolNames.HTTP_1_1)
        {
            this.configureCalled = configureCalled;
        }

        protected override void ConfigurePipeline(IChannelHandlerContext ctx, string protocol)
        {
            configureCalled.Set(true);
            Assert.Equal(ApplicationProtocolNames.HTTP_1_1, protocol);
        }
    }

    private sealed class CloseConsumer : IConsumer<IChannelHandlerContext>
    {
        public void Consume(IChannelHandlerContext ctx)
        {
            _ = ctx.Channel().CloseAsync();
        }
    }

    private sealed class InputShutdownConsumer : IConsumer<IChannelHandlerContext>
    {
        public void Consume(IChannelHandlerContext ctx)
        {
            ctx.FireUserEventTriggered(ChannelInputShutdownEvent.INSTANCE);
        }
    }

    private sealed class BufferingAlpnHandler : ApplicationProtocolNegotiationHandler
    {
        private readonly AtomicReference<byte[]> channelReadData;
        private readonly AtomicBoolean channelReadCompleteCalled;
        private readonly IConsumer<IChannelHandlerContext> pipelineConfigurator;

        internal BufferingAlpnHandler(AtomicReference<byte[]> channelReadData, AtomicBoolean channelReadCompleteCalled,
                                      IConsumer<IChannelHandlerContext> pipelineConfigurator)
            : base(ApplicationProtocolNames.HTTP_1_1)
        {
            this.channelReadData = channelReadData;
            this.channelReadCompleteCalled = channelReadCompleteCalled;
            this.pipelineConfigurator = pipelineConfigurator;
        }

        protected override void ConfigurePipeline(IChannelHandlerContext ctx, string protocol)
        {
            Assert.Equal(ApplicationProtocolNames.HTTP_1_1, protocol);
            ctx.Pipeline().AddLast(new ReadRecorder(channelReadData, channelReadCompleteCalled));

            if (pipelineConfigurator != null)
            {
                pipelineConfigurator.Consume(ctx);
            }
        }
    }

    private sealed class ReadRecorder : ChannelInboundHandlerAdapter
    {
        private readonly AtomicReference<byte[]> channelReadData;
        private readonly AtomicBoolean channelReadCompleteCalled;

        internal ReadRecorder(AtomicReference<byte[]> channelReadData, AtomicBoolean channelReadCompleteCalled)
        {
            this.channelReadData = channelReadData;
            this.channelReadCompleteCalled = channelReadCompleteCalled;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            channelReadData.Set((byte[]) msg);
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            channelReadCompleteCalled.Set(true);
        }
    }

    private sealed class SuccessBytesHandler : ChannelInboundHandlerAdapter
    {
        private readonly byte[] someBytes;

        internal SuccessBytesHandler(byte[] someBytes)
        {
            this.someBytes = someBytes;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                ctx.FireChannelRead(someBytes);
            }

            ctx.FireUserEventTriggered(evt);
        }
    }
}
