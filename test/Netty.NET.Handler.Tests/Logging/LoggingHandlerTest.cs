/*
 * Copyright 2012 The Netty Project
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
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Moq;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Handler.Logging;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Tests.Logging;

[CollectionDefinition(nameof(LoggingHandlerTestCollection), DisableParallelization = true)]
public sealed class LoggingHandlerTestCollection;

/**
 * Verifies the correct functionality of the {@link LoggingHandler}.
 */
// Install the factory before creating the handler, which caches its logger. Restore the global factory on teardown.
[Collection(nameof(LoggingHandlerTestCollection))]
public class LoggingHandlerTest : IDisposable
{

    private static readonly string LOGGER_NAME = typeof(LoggingHandler).FullName;

    private IInternalLoggerFactory oldLoggerFactory;
    /**
     * Custom logback appender which gets used to match on log messages.
     */
    private Mock<IInternalLogger> appender;

    static LoggingHandlerTest()
    {
        BeforeClass();
    }

    private static void BeforeClass()
    {
        Unpooled.Buffer();
    }

    public LoggingHandlerTest()
    {
        Setup();
    }

    public void Dispose()
    {
        Teardown();
    }

    private void Setup()
    {
        appender = new Mock<IInternalLogger>();
        appender.Setup(x => x.IsEnabled(It.IsAny<InternalLogLevel>()))
                .Returns((InternalLogLevel level) => level >= InternalLogLevel.DEBUG);
        oldLoggerFactory = InternalLoggerFactory.GetDefaultFactory();
        Mock<IInternalLoggerFactory> factory = new Mock<IInternalLoggerFactory>();
        factory.Setup(x => x.NewInstance(It.IsAny<string>()))
                .Returns((string name) => name == LOGGER_NAME ? appender.Object : oldLoggerFactory.NewInstance(name));
        InternalLoggerFactory.SetDefaultFactory(factory.Object);
    }

    private void Teardown()
    {
        InternalLoggerFactory.SetDefaultFactory(oldLoggerFactory);
    }

    [Fact]
    public void ShouldNotAcceptNullLogLevel()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            LogLevel level = null;
            new LoggingHandler(level);
        });
    }

    [Fact]
    public void ShouldApplyCustomLogLevel()
    {
        LoggingHandler handler = new LoggingHandler(LogLevel.INFO);
        Assert.Equal(LogLevel.INFO, handler.Level());
    }

    [Fact]
    public void ShouldLogChannelActive()
    {
        new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+ACTIVE$"))), Times.Once());
    }

    [Fact]
    public void ShouldLogChannelWritabilityChanged()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        // this is used to switch the channel to become unwritable
        channel.Config().SetWriteBufferLowWaterMark(5);
        channel.Config().SetWriteBufferHighWaterMark(10);
        _ = channel.WriteAsync("hello", TestContext.Current.CancellationToken);

        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+WRITABILITY CHANGED$"))),
                Times.Once());
    }

    [Fact]
    public void ShouldLogChannelRegistered()
    {
        new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+REGISTERED$"))),
                Times.Once());
    }

    [Fact]
    public async Task ShouldLogChannelClose()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        await channel.CloseAsync(TestContext.Current.CancellationToken);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+CLOSE$"))), Times.Once());
    }

    [Fact]
    public async Task ShouldLogChannelConnect()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        await channel.ConnectAsync(new IPEndPoint(IPAddress.Any, 80),
                cancellationToken: TestContext.Current.CancellationToken);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+CONNECT: 0.0.0.0:80$"))),
                Times.Once());
    }

    [Fact]
    public async Task ShouldLogChannelConnectWithLocalAddress()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        await channel.ConnectAsync(new IPEndPoint(IPAddress.Any, 80), new IPEndPoint(IPAddress.Any, 81),
                TestContext.Current.CancellationToken);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(
                "^\\[id: 0xembedded, L:embedded - R:embedded\\] CONNECT: 0.0.0.0:80, 0.0.0.0:81$"))), Times.Once());
    }

    [Fact]
    public async Task ShouldLogChannelDisconnect()
    {
        EmbeddedChannel channel = new DisconnectingEmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        await channel.ConnectAsync(new IPEndPoint(IPAddress.Any, 80),
                cancellationToken: TestContext.Current.CancellationToken);
        await channel.DisconnectAsync(TestContext.Current.CancellationToken);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+DISCONNECT$"))),
                Times.Once());
    }

    [Fact]
    public void ShouldLogChannelInactive()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.Pipeline().FireChannelInactive();
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+INACTIVE$"))),
                Times.Once());
    }

    [Fact]
    public void ShouldLogChannelBind()
    {
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        _ = channel.BindAsync(new IPEndPoint(IPAddress.Any, 80), TestContext.Current.CancellationToken);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+BIND: 0.0.0.0:80$"))),
                Times.Once());
    }

    [Fact]
    public void ShouldLogChannelUserEvent()
    {
        string userTriggered = "iAmCustom!";
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.Pipeline().FireUserEventTriggered(new string(userTriggered.AsSpan()));
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(),
                ArgThat(new RegexLogMatcher(".+USER_EVENT: " + userTriggered + '$'))), Times.Once());
    }

    [Fact]
    public void ShouldLogChannelException()
    {
        string msg = "illegalState";
        Exception cause = new InvalidOperationException(msg);
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.Pipeline().FireExceptionCaught(cause);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(
                ".+EXCEPTION: " + cause.GetType().FullName + ": " + msg + '$')), It.IsAny<Exception>()), Times.Once());
    }

    [Fact]
    public void ShouldLogDataWritten()
    {
        string msg = "hello";
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteOutbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+WRITE: " + msg + '$'))),
                Times.Once());
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+FLUSH$"))), Times.Once());
    }

    [Fact]
    public void ShouldLogNonByteBufDataRead()
    {
        string msg = "hello";
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+READ: " + msg + '$'))),
                Times.Once());

        string handledMsg = channel.ReadInbound<string>();
        Assert.Same(msg, handledMsg);
        Assert.Null(channel.ReadInbound());
    }

    [Fact]
    public void ShouldLogByteBufDataRead()
    {
        ByteBuf msg = Unpooled.CopiedBuffer("hello", Encoding.UTF8);
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(),
                ArgThat(new RegexLogMatcher(".+READ: " + msg.ReadableBytes() + "B$", true))), Times.Once());

        ByteBuf handledMsg = channel.ReadInbound<ByteBuf>();
        Assert.Same(msg, handledMsg);
        handledMsg.Release();
        Assert.Null(channel.ReadInbound());
    }

    [Fact]
    public void ShouldLogByteBufDataReadWithSimpleFormat()
    {
        ByteBuf msg = Unpooled.CopiedBuffer("hello", Encoding.UTF8);
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN, ByteBufFormat.SIMPLE));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(),
                ArgThat(new RegexLogMatcher(".+READ: " + msg.ReadableBytes() + "B$", false))), Times.Once());

        ByteBuf handledMsg = channel.ReadInbound<ByteBuf>();
        Assert.Same(msg, handledMsg);
        handledMsg.Release();
        Assert.Null(channel.ReadInbound());
    }

    [Fact]
    public void ShouldLogEmptyByteBufDataRead()
    {
        ByteBuf msg = Unpooled.EmptyBuffer;
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+READ: 0B$", false))),
                Times.Once());

        ByteBuf handledMsg = channel.ReadInbound<ByteBuf>();
        Assert.Same(msg, handledMsg);
        Assert.Null(channel.ReadInbound());
    }

    [Fact]
    public void ShouldLogByteBufHolderDataRead()
    {
        IByteBufHolder msg = new FoobarByteBufHolder(Unpooled.CopiedBuffer("hello", Encoding.UTF8));

        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(),
                ArgThat(new RegexLogMatcher(".+READ: foobar, 5B$", true))), Times.Once());

        IByteBufHolder handledMsg = channel.ReadInbound<IByteBufHolder>();
        Assert.Same(msg, handledMsg);
        handledMsg.Release();
        Assert.Null(channel.ReadInbound());
    }

    private sealed class FoobarByteBufHolder : DefaultByteBufHolder
    {
        internal FoobarByteBufHolder(ByteBuf data) : base(data)
        {
        }

        public override string ToString()
        {
            return "foobar";
        }
    }

    [Fact]
    public void ShouldLogChannelReadComplete()
    {
        ByteBuf msg = Unpooled.EmptyBuffer;
        EmbeddedChannel channel = new EmbeddedChannel(new LoggingHandler(LogLevel.WARN));
        channel.WriteInbound(msg);
        appender.Verify(x => x.Log(It.IsAny<InternalLogLevel>(), ArgThat(new RegexLogMatcher(".+READ COMPLETE$"))),
                Times.Once());
    }

    private static string ArgThat(RegexLogMatcher matcher)
    {
        return Moq.Match.Create<string>(matcher.Matches);
    }

    /**
     * A custom EasyMock matcher that matches on Logback messages.
     */
    private sealed class RegexLogMatcher
    {

        private readonly string expected;
        private readonly bool shouldContainNewline;
        private string actualMsg;

        internal RegexLogMatcher(string expected) : this(expected, false)
        {
        }

        internal RegexLogMatcher(string expected, bool shouldContainNewline)
        {
            this.expected = expected;
            this.shouldContainNewline = shouldContainNewline;
        }

        public bool Matches(string actual)
        {
            // Match only the first line to skip the validation of hex-dump format.
            actualMsg = Regex.Split(actual, "(?s)[\\r\\n]+")[0];
            if (Regex.IsMatch(actualMsg, "\\A(?:" + expected + ")\\z"))
            {
                // The presence of a newline implies a hex-dump was logged
                return actual.Contains(StringUtil.NEWLINE) == shouldContainNewline;
            }

            return false;
        }
    }

    private sealed class DisconnectingEmbeddedChannel : EmbeddedChannel
    {

        internal DisconnectingEmbeddedChannel(params IChannelHandler[] handlers) : base(true, handlers)
        {
        }
    }
}
