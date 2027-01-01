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
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Handler.Codec;
using Netty.NET.Transport.Channels;
using AuthSslProtocols = System.Security.Authentication.SslProtocols;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Ssl;

/**
 * Adds <a href="https://en.wikipedia.org/wiki/Transport_Layer_Security">SSL
 * &middot; TLS</a> and StartTLS support to a {@link Channel}.  Please refer
 * to the <strong>"SecureChat"</strong> example in the distribution or the web
 * site for the detailed usage.
 *
 * <h3>Beginning the handshake</h3>
 * <p>
 * Beside using the handshake {@link ChannelFuture} to get notified about the completion of the handshake it's
 * also possible to detect it by implement the
 * {@link ChannelInboundHandler#userEventTriggered(ChannelHandlerContext, Object)}
 * method and check for a {@link SslHandshakeCompletionEvent}.
 *
 * <h3>Handshake</h3>
 * <p>
 * The handshake will be automatically issued for you once the {@link Channel} is active and
 * {@link SSLEngine#getUseClientMode()} returns {@code true}.
 * So no need to bother with it by your self.
 *
 * <h3>Closing the session</h3>
 * <p>
 * To close the SSL session, the {@link #closeOutbound()} method should be
 * called to send the {@code close_notify} message to the remote peer. One
 * exception is when you close the {@link Channel} - {@link SslHandler}
 * intercepts the close request and send the {@code close_notify} message
 * before the channel closure automatically.  Once the SSL session is closed,
 * it is not reusable, and consequently you should create a new
 * {@link SslHandler} with a new {@link SSLEngine} as explained in the
 * following section.
 *
 * <h3>Restarting the session</h3>
 * <p>
 * To restart the SSL session, you must remove the existing closed
 * {@link SslHandler} from the {@link ChannelPipeline}, insert a new
 * {@link SslHandler} with a new {@link SSLEngine} into the pipeline,
 * and start the handshake process as described in the first section.
 *
 * <h3>Implementing StartTLS</h3>
 * <p>
 * <a href="https://en.wikipedia.org/wiki/STARTTLS">StartTLS</a> is the
 * communication pattern that secures the wire in the middle of the plaintext
 * connection.  Please note that it is different from SSL &middot; TLS, that
 * secures the wire from the beginning of the connection.  Typically, StartTLS
 * is composed of three steps:
 * <ol>
 * <li>Client sends a StartTLS request to server.</li>
 * <li>Server sends a StartTLS response to client.</li>
 * <li>Client begins SSL handshake.</li>
 * </ol>
 * If you implement a server, you need to:
 * <ol>
 * <li>create a new {@link SslHandler} instance with {@code startTls} flag set
 *     to {@code true},</li>
 * <li>insert the {@link SslHandler} to the {@link ChannelPipeline}, and</li>
 * <li>write a StartTLS response.</li>
 * </ol>
 * Please note that you must insert {@link SslHandler} <em>before</em> sending
 * the StartTLS response.  Otherwise the client can send begin SSL handshake
 * before {@link SslHandler} is inserted to the {@link ChannelPipeline}, causing
 * data corruption.
 * <p>
 * The client-side implementation is much simpler.
 * <ol>
 * <li>Write a StartTLS request,</li>
 * <li>wait for the StartTLS response,</li>
 * <li>create a new {@link SslHandler} instance with {@code startTls} flag set
 *     to {@code false},</li>
 * <li>insert the {@link SslHandler} to the {@link ChannelPipeline}, and</li>
 * <li>Initiate SSL handshake.</li>
 * </ol>
 *
 * <h3>Known issues</h3>
 * <p>
 * Because of a known issue with the current implementation of the SslEngine that comes
 * with Java it may be possible that you see blocked IO-Threads while a full GC is done.
 * <p>
 * So if you are affected you can workaround this problem by adjust the cache settings
 * like shown below:
 *
 * <pre>
 *     SslContext context = ...;
 *     context.getServerSessionContext().setSessionCacheSize(someSaneSize);
 *     context.getServerSessionContext().setSessionTime(someSameTimeout);
 * </pre>
 * <p>
 * What values to use here depends on the nature of your application and should be set
 * based on monitoring and debugging of it.
 * For more details see
 * <a href="https://github.com/netty/netty/issues/832">#832</a> in our issue tracker.
 */
// The mediation stream delivers whole TLS records and completes pending SslStream reads inline so processing stays on
// the event loop.
public class SslHandler : ByteToMessageDecoder, IChannelOutboundHandler
{
    private static readonly IInternalLogger logger =
            InternalLoggerFactory.GetInstance(typeof(SslHandler));
    private static readonly Regex IGNORABLE_ERROR_MESSAGE = CompileJavaPattern(
            "^.*(?:connection.*(?:reset|closed|abort|broken)|broken.*pipe).*$");
    private const int STATE_SENT_FIRST_MESSAGE = 1;
    private const int STATE_FLUSHED_BEFORE_HANDSHAKE = 1 << 1;
    private const int STATE_READ_DURING_HANDSHAKE = 1 << 2;
    private const int STATE_HANDSHAKE_STARTED = 1 << 3;
    /**
     * Set by wrap*() methods when something is produced.
     * {@link #channelReadComplete(ChannelHandlerContext)} will check this flag, clear it, and call ctx.flush().
     */
    private const int STATE_NEEDS_FLUSH = 1 << 4;
    private const int STATE_OUTBOUND_CLOSED = 1 << 5;
    private const int STATE_CLOSE_NOTIFY = 1 << 6;
    private const int STATE_PROCESS_TASK = 1 << 7;
    /**
     * This flag is used to determine if we need to call {@link ChannelHandlerContext#read()} to consume more data
     * when {@link ChannelConfig#isAutoRead()} is {@code false}.
     */
    private const int STATE_FIRE_CHANNEL_READ = 1 << 8;
    private const int STATE_UNWRAP_REENTRY = 1 << 9;

    /**
     * <a href="https://tools.ietf.org/html/rfc5246#section-6.2">2^14</a> which is the maximum sized plaintext chunk
     * allowed by the TLS RFC.
     */
    internal const int MAX_PLAINTEXT_LENGTH = 16 * 1024;

    // SSL.SSL_MAX_RECORD_LENGTH in netty-tcnative-boringssl-static 2.0.85.Final.
    internal const int MAX_RECORD_SIZE = 33344;

    // CLR: SSLSession.getPacketBufferSize(): the largest TLS record, a 5-byte header and a TLSCiphertext fragment whose
    // "length MUST NOT exceed 2^14 + 2048" (https://www.rfc-editor.org/rfc/rfc5246.txt, section 6.2.3). SslStream has no
    // session buffer sizes.
    internal const int PACKET_BUFFER_SIZE = SslUtils.SSL_RECORD_HEADER_LENGTH + MAX_PLAINTEXT_LENGTH + 2048;

    // BEGIN Platform-dependent flags

    /**
     * {@code true} if and only if {@link SSLEngine} expects a direct buffer and so if a heap buffer
     * is given will make an extra memory copy.
     */
    private bool WantsDirectBuffer => openSslEngine != null;

    // END Platform-dependent flags

    /**
     * When using JDK {@link SSLEngine}, we use {@link #MERGE_CUMULATOR} because it works only with
     * one {@link ByteBuffer}.
     *
     * When using {@link OpenSslEngine}, we can use {@link #COMPOSITE_CUMULATOR} because it has
     * {@link OpenSslEngine#unwrap(ByteBuffer[], ByteBuffer[])} which works with multiple {@link ByteBuffer}s
     * and which does not need to do extra memory copies.
     */
    private ICumulator Cumulator => openSslEngine == null ? MERGE_CUMULATOR : COMPOSITE_CUMULATOR;

    private volatile IChannelHandlerContext ctx;
    private readonly SslStream engine;
    private readonly ReferenceCountedOpenSslEngine openSslEngine;
    private readonly IExecutor delegatedTaskExecutor;
    private bool flushingTaskOutput;

    private readonly bool startTls;

    private readonly SslTasksRunner sslTaskRunnerForUnwrap;
    private readonly SslTasksRunner sslTaskRunner;

    private SslHandlerCoalescingBufferQueue pendingUnencryptedWrites;
    private Queue<(Task Completion, int Bytes)> pendingEncryptedWrites;
    private long pendingEncryptedBytes;
    private Task resumeWrapFuture;
    private bool wrapPending;
    private TaskCompletionSource deferredCloseNotifyPromise;
    private TaskCompletionSource<IChannel> handshakePromise = NewChannelPromise();
    private readonly TaskCompletionSource<IChannel> sslClosePromise = NewChannelPromise();

    private int packetLength;
    private int state;

    // CLR: C# has no volatile long; the volatile fields are read and written through Volatile.Read/Write
    // (https://learn.microsoft.com/en-us/dotnet/api/system.threading.volatile?view=net-10.0).
    private long handshakeTimeoutMillis = 10000;
    private long closeNotifyFlushTimeoutMillis = 3000;
    private long closeNotifyReadTimeoutMillis;
    internal volatile int wrapDataSize = MAX_PLAINTEXT_LENGTH;

    /**
     * Creates a new instance which runs all delegated tasks directly on the {@link EventExecutor}.
     *
     * @param engine  the {@link SSLEngine} this handler will use
     */
    public SslHandler(SslClientAuthenticationOptions options) : this(options, false)
    {
    }

    /**
     * Creates a new instance which runs all delegated tasks directly on the {@link EventExecutor}.
     *
     * @param engine    the {@link SSLEngine} this handler will use
     * @param startTls  {@code true} if the first write request shouldn't be
     *                  encrypted by the {@link SSLEngine}
     */
    public SslHandler(SslClientAuthenticationOptions options, bool startTls)
        : this(ObjectUtil.CheckNotNull(options, "options"), null, startTls)
    {
    }

    public SslHandler(SslServerAuthenticationOptions options) : this(options, false)
    {
    }

    public SslHandler(SslServerAuthenticationOptions options, bool startTls)
        : this(null, ObjectUtil.CheckNotNull(options, "options"), startTls)
    {
    }

    internal SslHandler(ReferenceCountedOpenSslEngine engine, bool startTls, IExecutor delegatedTaskExecutor = null)
        : this(startTls, engine)
    {
        this.delegatedTaskExecutor = delegatedTaskExecutor ?? ImmediateExecutor.INSTANCE;
    }

    private SslHandler(SslClientAuthenticationOptions clientOptions, SslServerAuthenticationOptions serverOptions,
                       bool startTls) : this(startTls)
    {
        this.clientOptions = clientOptions;
        this.serverOptions = serverOptions;
        mediation = new MediationStream(this);
        engine = new SslStream(mediation, false);
        CapturePeerCertificates();
    }

    private SslHandler(bool startTls, ReferenceCountedOpenSslEngine nativeEngine = null)
    {
        openSslEngine = nativeEngine;
        this.startTls = startTls;
        SetCumulator(Cumulator);
        sslTaskRunnerForUnwrap = new SslTasksRunner(this, true);
        sslTaskRunner = new SslTasksRunner(this, false);
        onEngineProgress = OnEngineProgress;
    }

    public long GetHandshakeTimeoutMillis()
    {
        return Volatile.Read(ref handshakeTimeoutMillis);
    }

    public void SetHandshakeTimeout(TimeSpan handshakeTimeout)
    {
        SetHandshakeTimeoutMillis(ToMillis(handshakeTimeout));
    }

    public void SetHandshakeTimeoutMillis(long handshakeTimeoutMillis)
    {
        Volatile.Write(ref this.handshakeTimeoutMillis,
                ObjectUtil.CheckPositiveOrZero(handshakeTimeoutMillis, "handshakeTimeoutMillis"));
    }

    /**
     * Sets the number of bytes to pass to each {@link SSLEngine#wrap(ByteBuffer[], int, int, ByteBuffer)} call.
     * <p>
     * This value will partition data which is passed to write
     * {@link #write(ChannelHandlerContext, Object, ChannelPromise)}. The partitioning will work as follows:
     * <ul>
     * <li>If {@code wrapDataSize <= 0} then we will write each data chunk as is.</li>
     * <li>If {@code wrapDataSize > data size} then we will attempt to aggregate multiple data chunks together.</li>
     * <li>If {@code wrapDataSize > data size}  Else if {@code wrapDataSize <= data size} then we will divide the data
     * into chunks of {@code wrapDataSize} when writing.</li>
     * </ul>
     * <p>
     * If the {@link SSLEngine} doesn't support a gather wrap operation (e.g. {@link SslProvider#OPENSSL}) then
     * aggregating data before wrapping can help reduce the ratio between TLS overhead vs data payload which will lead
     * to better goodput. Writing fixed chunks of data can also help target the underlying transport's (e.g. TCP)
     * frame size. Under lossy/congested network conditions this may help the peer get full TLS packets earlier and
     * be able to do work sooner, as opposed to waiting for the all the pieces of the TLS packet to arrive.
     * @param wrapDataSize the number of bytes which will be passed to each
     *      {@link SSLEngine#wrap(ByteBuffer[], int, int, ByteBuffer)} call.
     */
    [UnstableApi]
    public void SetWrapDataSize(int wrapDataSize)
    {
        this.wrapDataSize = wrapDataSize;
    }

    /**
     * Gets the timeout for flushing the close_notify that was triggered by closing the
     * {@link Channel}. If the close_notify was not flushed in the given timeout the {@link Channel} will be closed
     * forcibly.
     */
    public long GetCloseNotifyFlushTimeoutMillis()
    {
        return Volatile.Read(ref closeNotifyFlushTimeoutMillis);
    }

    /**
     * Sets the timeout for flushing the close_notify that was triggered by closing the
     * {@link Channel}. If the close_notify was not flushed in the given timeout the {@link Channel} will be closed
     * forcibly.
     */
    public void SetCloseNotifyFlushTimeout(TimeSpan closeNotifyFlushTimeout)
    {
        SetCloseNotifyFlushTimeoutMillis(ToMillis(closeNotifyFlushTimeout));
    }

    /**
     * See {@link #setCloseNotifyFlushTimeout(long, TimeUnit)}.
     */
    public void SetCloseNotifyFlushTimeoutMillis(long closeNotifyFlushTimeoutMillis)
    {
        Volatile.Write(ref this.closeNotifyFlushTimeoutMillis, ObjectUtil.CheckPositiveOrZero(closeNotifyFlushTimeoutMillis,
                "closeNotifyFlushTimeoutMillis"));
    }

    /**
     * Gets the timeout (in ms) for receiving the response for the close_notify that was triggered by closing the
     * {@link Channel}. This timeout starts after the close_notify message was successfully written to the
     * remote peer. Use {@code 0} to directly close the {@link Channel} and not wait for the response.
     */
    public long GetCloseNotifyReadTimeoutMillis()
    {
        return Volatile.Read(ref closeNotifyReadTimeoutMillis);
    }

    /**
     * Sets the timeout  for receiving the response for the close_notify that was triggered by closing the
     * {@link Channel}. This timeout starts after the close_notify message was successfully written to the
     * remote peer. Use {@code 0} to directly close the {@link Channel} and not wait for the response.
     */
    public void SetCloseNotifyReadTimeout(TimeSpan closeNotifyReadTimeout)
    {
        SetCloseNotifyReadTimeoutMillis(ToMillis(closeNotifyReadTimeout));
    }

    /**
     * See {@link #setCloseNotifyReadTimeout(long, TimeUnit)}.
     */
    public void SetCloseNotifyReadTimeoutMillis(long closeNotifyReadTimeoutMillis)
    {
        Volatile.Write(ref this.closeNotifyReadTimeoutMillis, ObjectUtil.CheckPositiveOrZero(closeNotifyReadTimeoutMillis,
                "closeNotifyReadTimeoutMillis"));
    }

    internal ReferenceCountedOpenSslEngine OpenSslEngine()
    {
        return openSslEngine;
    }

    internal SslStream Engine()
    {
        return engine;
    }

    internal void SetEnabledProtocols(AuthSslProtocols protocols)
    {
        if (clientOptions != null)
        {
            clientOptions.EnabledSslProtocols = protocols;
        }
        else
        {
            serverOptions.EnabledSslProtocols = protocols;
        }

        protocolsConfigured = true;
    }

    internal SslClientAuthenticationOptions ClientOptions()
    {
        return clientOptions;
    }

    internal SslServerAuthenticationOptions ServerOptions()
    {
        return serverOptions;
    }

    // SslStream exposes only the RemoteCertificate, so the chain is the one SslStream built for the remote
    // certificate and passed to the validation callback (see CapturePeerCertificates): the remote certificate
    // followed by its issuers. When SslStream skipped the callback (a resumed session) or the chain has no element,
    // it is the RemoteCertificate alone.
    internal X509Certificate2[] PeerCertificates()
    {
        if (openSslEngine != null)
        {
            try
            {
                return openSslEngine.GetSession().GetPeerCertificates();
            }
            catch (SslPeerUnverifiedException)
            {
                return null;
            }
        }

        X509Certificate2[] certificates = Volatile.Read(ref peerCertificates);
        if (certificates != null)
        {
            return certificates;
        }

        X509Certificate remote = engine.RemoteCertificate;
        return remote == null ? null : new[] { X509CertificateLoader.LoadCertificate(remote.GetRawCertData()) };
    }

    // CLR-only helper for PeerCertificates(): wraps the options' RemoteCertificateValidationCallback so that it records
    // the chain SslStream passes for this handler's SslStream ("chain: The chain of certificate authorities associated
    // with the remote certificate",
    // https://learn.microsoft.com/en-us/dotnet/api/system.net.security.remotecertificatevalidationcallback?view=net-10.0)
    // and then decides as before: the configured callback, or without one SslStream's own decision, "success =
    // sslPolicyErrors == SslPolicyErrors.None" after clearing RemoteCertificateNotAvailable when no remote certificate is
    // required (VerifyRemoteCertificateCore,
    // https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.Security/src/System/Net/Security/SslStream.Protocol.cs).
    // A remote certificate is required of a server and, when ClientCertificateRequired is set, of a client. The chain
    // elements are copied, as SslStream disposes the chain after the callback. The sender check keeps options shared
    // by several handlers from recording one handler's peer in another.
    private void CapturePeerCertificates()
    {
        if (clientOptions != null)
        {
            RemoteCertificateValidationCallback configured = clientOptions.RemoteCertificateValidationCallback;
            clientOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                    VerifyAndCapturePeer(sender, certificate, chain, errors, configured, true);
        }
        else
        {
            RemoteCertificateValidationCallback configured = serverOptions.RemoteCertificateValidationCallback;
            SslServerAuthenticationOptions options = serverOptions;
            serverOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                    VerifyAndCapturePeer(sender, certificate, chain, errors, configured,
                            options.ClientCertificateRequired);
        }
    }

    private bool VerifyAndCapturePeer(object sender, X509Certificate certificate, X509Chain chain,
                                      SslPolicyErrors errors, RemoteCertificateValidationCallback configured,
                                      bool remoteCertificateRequired)
    {
        if (ReferenceEquals(sender, engine) && certificate != null)
        {
            List<X509Certificate2> certificates = new List<X509Certificate2>();

            if (chain != null)
            {
                foreach (X509ChainElement element in chain.ChainElements)
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(element.Certificate.RawData));
                }
            }

            if (certificates.Count == 0)
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
            }

            Volatile.Write(ref peerCertificates, certificates.ToArray());
        }

        if (configured != null)
        {
            return configured(sender, certificate, chain, errors);
        }

        if (!remoteCertificateRequired)
        {
            errors &= ~SslPolicyErrors.RemoteCertificateNotAvailable;
        }

        return errors == SslPolicyErrors.None;
    }

    /**
     * Returns the name of the current application-level protocol.
     *
     * @return the protocol name or {@code null} if application-level protocol has not been negotiated
     */
    // CLR: the ApplicationProtocolAccessor of the SSLEngine wrappers is SslStream.NegotiatedApplicationProtocol ("The
    // negotiated application protocol in TLS handshake",
    // https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream?view=net-10.0), read when the first
    // handshake completed and decoded as UTF-8, the encoding of the SslApplicationProtocol(string) constructor
    // (https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.Security/src/System/Net/Security/SslApplicationProtocol.cs).
    // An empty protocol (no ALPN) is null, as in Java.
    public string ApplicationProtocol()
    {
        return openSslEngine != null ? openSslEngine.GetNegotiatedApplicationProtocol() : negotiatedApplicationProtocol;
    }

    /**
     * Returns a {@link Future} that will get notified once the current TLS handshake completes.
     *
     * @return the {@link Future} for the initial TLS handshake if {@link #renegotiate()} was not invoked.
     *         The {@link Future} for the most recent {@linkplain #renegotiate() TLS renegotiation} otherwise.
     */
    public Task<IChannel> HandshakeTask()
    {
        return handshakePromise.Task;
    }

    /**
     * Sends an SSL {@code close_notify} message to the specified channel and
     * destroys the underlying {@link SSLEngine}. This will <strong>not</strong> close the underlying
     * {@link Channel}. If you want to also close the {@link Channel} use {@link Channel#close()} or
     * {@link ChannelHandlerContext#close()}
     */
    public Task CloseOutboundAsync()
    {
        IChannelHandlerContext ctx = this.ctx;
        TaskCompletionSource promise = NewUserPromise();

        if (ctx.Executor().InEventLoop())
        {
            CloseOutbound0(promise);
        }
        else
        {
            ctx.Executor().Execute(() => CloseOutbound0(promise));
        }

        return promise.Task;
    }

    private void CloseOutbound0(TaskCompletionSource promise)
    {
        SetState(STATE_OUTBOUND_CLOSED);

        try
        {
            CloseOutboundAndFlush(ctx, promise);
        }
        catch (Exception e)
        {
            if (!promise.TrySetException(e))
            {
                logger.Warn("{} flush() raised a masked exception.", ctx.Channel(), e);
            }
        }
    }

    /**
     * Return the {@link Future} that will get notified if the inbound of the {@link SSLEngine} is closed.
     *
     * This method will return the same {@link Future} all the time.
     *
     * @see SSLEngine
     */
    public Task<IChannel> SslCloseTask()
    {
        return sslClosePromise.Task;
    }

    protected override void HandlerRemoved0(IChannelHandlerContext ctx)
    {
        try
        {
            if (pendingUnencryptedWrites != null && !pendingUnencryptedWrites.IsEmpty())
            {
                // Check if queue is not empty first because create a new ChannelException is expensive
                pendingUnencryptedWrites.ReleaseAndFailAll(
                  new ChannelException("Pending write on removal of SslHandler"));
            }

            pendingUnencryptedWrites = null;
            resumeWrapFuture = null;
            pendingEncryptedWrites?.Clear();
            pendingEncryptedBytes = 0;
            deferredCloseNotifyPromise?.TrySetException(new ChannelException("SslHandler removed before close_notify"));
            deferredCloseNotifyPromise = null;

            AuthenticationException cause = null;

            // If the handshake or SSLEngine closure is not done yet we should fail corresponding promise and
            // notify the rest of the
            // pipeline.
            if (!handshakePromise.Task.IsCompleted)
            {
                cause = new AuthenticationException("SslHandler removed before handshake completed");
                if (handshakePromise.TrySetException(cause))
                {
                    ctx.FireUserEventTriggered(new SslHandshakeCompletionEvent(cause));
                }
            }

            if (!sslClosePromise.Task.IsCompleted)
            {
                if (cause == null)
                {
                    cause = new AuthenticationException("SslHandler removed before SSLEngine was closed");
                }

                NotifyClosePromise(cause);
            }
        }
        finally
        {
            EngineDispose();
        }
    }

    public virtual Task BindAsync(IChannelHandlerContext ctx, EndPoint localAddress,
                                  CancellationToken cancellationToken)
    {
        return ctx.BindAsync(localAddress, cancellationToken);
    }

    public virtual Task ConnectAsync(IChannelHandlerContext ctx, EndPoint remoteAddress, EndPoint localAddress,
                                     CancellationToken cancellationToken)
    {
        return ctx.ConnectAsync(remoteAddress, localAddress, cancellationToken);
    }

    public virtual Task DeregisterAsync(IChannelHandlerContext ctx, CancellationToken cancellationToken)
    {
        return ctx.DeregisterAsync(cancellationToken);
    }

    public virtual Task DisconnectAsync(IChannelHandlerContext ctx,
                                        CancellationToken cancellationToken)
    {
        return CloseOutboundAndChannel(ctx, cancellationToken, true);
    }

    public virtual Task CloseAsync(IChannelHandlerContext ctx,
                                   CancellationToken cancellationToken)
    {
        return CloseOutboundAndChannel(ctx, cancellationToken, false);
    }

    public virtual void Read(IChannelHandlerContext ctx)
    {
        if (!handshakePromise.Task.IsCompleted)
        {
            SetState(STATE_READ_DURING_HANDSHAKE);
        }

        ctx.Read();
    }

    private static InvalidOperationException NewPendingWritesNullException()
    {
        return new InvalidOperationException("pendingUnencryptedWrites is null, handlerRemoved0 called?");
    }

    public virtual Task WriteAsync(IChannelHandlerContext ctx, object msg, CancellationToken cancellationToken)
    {
        if (!(msg is ByteBuf))
        {
            UnsupportedMessageTypeException exception = new UnsupportedMessageTypeException(msg, typeof(ByteBuf));
            ReferenceCountUtil.SafeRelease(msg);

            return Task.FromException(exception);
        }
        else if (pendingUnencryptedWrites == null)
        {
            ReferenceCountUtil.SafeRelease(msg);

            return Task.FromException(NewPendingWritesNullException());
        }
        else
        {
            TaskCompletionSource promise = NewUserPromise();

            if (cancellationToken.CanBeCanceled)
            {
                CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(
                        static (s, token) => ((TaskCompletionSource) s).TrySetCanceled(token), promise);
                _ = promise.Task.ContinueWith(static (_, r) => ((CancellationTokenRegistration) r).Unregister(),
                        registration, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
            }

            pendingUnencryptedWrites.Add((ByteBuf) msg, promise);
            return promise.Task;
        }
    }

    public virtual void Flush(IChannelHandlerContext ctx)
    {
        // Do not encrypt the first write request if this handler is
        // created with startTLS flag turned on.
        if (startTls && !IsStateSet(STATE_SENT_FIRST_MESSAGE))
        {
            SetState(STATE_SENT_FIRST_MESSAGE);
            _ = pendingUnencryptedWrites.WriteAndRemoveAllAsync(ctx);
            ForceFlush(ctx);
            // Explicit start handshake processing once we send the first message. This will also ensure
            // we will schedule the timeout if needed.
            StartHandshakeProcessing(true);
            return;
        }

        if (IsStateSet(STATE_PROCESS_TASK))
        {
            return;
        }

        try
        {
            WrapAndFlush(ctx);
        }
        catch (Exception cause)
        {
            SetHandshakeFailure(ctx, cause);
            // PlatformDependent.throwException(cause) rethrows the cause unchanged, which is throw;.
            throw;
        }
    }

    private void WrapAndFlush(IChannelHandlerContext ctx)
    {
        if (pendingUnencryptedWrites.IsEmpty())
        {
            // It's important to NOT use a voidPromise here as the user
            // may want to add a ChannelFutureListener to the ChannelPromise later.
            //
            // See https://github.com/netty/netty/issues/3364
            pendingUnencryptedWrites.Add(Unpooled.EmptyBuffer, NewPromise());
        }

        if (!handshakePromise.Task.IsCompleted)
        {
            SetState(STATE_FLUSHED_BEFORE_HANDSHAKE);
        }

        try
        {
            Wrap(ctx, false);
        }
        finally
        {
            // We may have written some parts of data before an exception was thrown so ensure we always flush.
            // See https://github.com/netty/netty/issues/3900#issuecomment-172481830
            ForceFlush(ctx);
        }
    }

    // This method will not call setHandshakeFailure(...) !
    private void Wrap(IChannelHandlerContext ctx, bool inUnwrap)
    {
        ByteBuf @out = null;
        IByteBufAllocator alloc = ctx.Alloc();

        try
        {
            int wrapDataSize = this.wrapDataSize;

            // Only continue to loop if the handler was not removed in the meantime.
            // See https://github.com/netty/netty/issues/5860
            while (!ctx.IsRemoved() && !pendingUnencryptedWrites.IsEmpty())
            {
                if (SuspendWrapIfNeeded(ctx))
                {
                    break;
                }

                TaskCompletionSource promise = NewPromise();
                ByteBuf buf = wrapDataSize > 0 ?
                        pendingUnencryptedWrites.Remove(alloc, wrapDataSize, promise) :
                        pendingUnencryptedWrites.RemoveFirst(promise);
                if (buf == null)
                {
                    break;
                }

                EngineResult result;

                try
                {
                    if (buf.ReadableBytes() > MAX_PLAINTEXT_LENGTH)
                    {
                        // If we pulled a buffer larger than the supported packet size, we can slice it up and
                        // iteratively, encrypting multiple packets into a single larger buffer. This substantially
                        // saves on allocations for large responses. Here we estimate how large of a buffer we need.
                        // If we overestimate a bit, that's fine. If we underestimate, we'll simply re-enqueue the
                        // remaining buffer and get it on the next outer loop.
                        int readableBytes = buf.ReadableBytes();
                        int numPackets = readableBytes / MAX_PLAINTEXT_LENGTH;

                        if (readableBytes % MAX_PLAINTEXT_LENGTH != 0)
                        {
                            numPackets += 1;
                        }

                        if (@out == null)
                        {
                            @out = AllocateOutNetBuf(ctx, readableBytes, numPackets);
                        }

                        result = WrapMultiple(alloc, buf, @out);
                    }
                    else
                    {
                        if (@out == null)
                        {
                            @out = AllocateOutNetBuf(ctx, buf.ReadableBytes(), 1);
                        }

                        result = Wrap(alloc, buf, @out);
                    }
                }
                catch (Exception e)
                {
                    // Either wrapMultiple(...), wrap(...) or allocateOutNetBuf(...) did throw.
                    // In this case we need to release the buffer that we removed from pendingUnencryptedWrites
                    // before failing the promise and rethrowing it. Failing to do so would result in a buffer leak.
                    // See https://github.com/netty/netty/issues/14644
                    //
                    // We don't need to release out here as this is done in a finally block already.
                    buf.Release();
                    promise.TrySetException(e);
                    throw;
                }

                if (buf.IsReadable())
                {
                    pendingUnencryptedWrites.AddFirst(buf, promise);
                    // When we add the buffer/promise pair back we need to be sure we don't complete the promise
                    // later. We only complete the promise if the buffer is completely consumed.
                    promise = null;
                }
                else
                {
                    buf.Release();
                }

                // We need to write any data before we invoke any methods which may trigger re-entry, otherwise
                // writes may occur out of order and TLS sequencing may be off (e.g. SSLV3_ALERT_BAD_RECORD_MAC).
                if (@out.IsReadable())
                {
                    ByteBuf b = @out;
                    @out = null;

                    promise ??= NewPromise();
                    pendingEncryptedWrites ??= new Queue<(Task, int)>();
                    pendingEncryptedWrites.Enqueue((promise.Task, b.ReadableBytes()));
                    pendingEncryptedBytes += b.ReadableBytes();
                    Cascade(ctx.WriteAsync(b), promise);
                }
                else if (promise != null)
                {
                    Cascade(ctx.WriteAsync(Unpooled.EmptyBuffer), promise);
                }
                // else out is not readable we can re-use it and so save an extra allocation

                if (result.GetStatus() == Status.CLOSED)
                {
                    // First check if there is any write left that needs to be failed, if there is none we don't need
                    // to create a new exception or obtain an existing one.
                    if (!pendingUnencryptedWrites.IsEmpty())
                    {
                        // Make a best effort to preserve any exception that way previously encountered from the
                        // handshake or the transport, else fallback to a general error.
                        Exception exception = CauseOf(handshakePromise.Task);
                        if (exception == null)
                        {
                            exception = CauseOf(sslClosePromise.Task);
                            if (exception == null)
                            {
                                exception = new SslClosedEngineException("SSLEngine closed already");
                            }
                        }

                        pendingUnencryptedWrites.ReleaseAndFailAll(exception);
                    }

                    return;
                }
                else
                {
                    switch (result.GetHandshakeStatus())
                    {
                        case HandshakeStatus.NEED_TASK:
                            if (!RunDelegatedTasks(inUnwrap))
                            {
                                // We scheduled a task on the delegatingTaskExecutor, so stop processing as we will
                                // resume once the task completes.
                                goto outer_break;
                            }

                            break;
                        case HandshakeStatus.FINISHED:
                        case HandshakeStatus.NOT_HANDSHAKING: // work around for android bug that skips the FINISHED state.
                            SetHandshakeSuccess();
                            break;
                        case HandshakeStatus.NEED_WRAP:
                            // If we are expected to wrap again and we produced some data we need to ensure there
                            // is something in the queue to process as otherwise we will not try again before there
                            // was more added. Failing to do so may fail to produce an alert that can be
                            // consumed by the remote peer.
                            if (result.BytesProduced() > 0 && pendingUnencryptedWrites.IsEmpty())
                            {
                                pendingUnencryptedWrites.Add(Unpooled.EmptyBuffer);
                            }

                            break;
                        case HandshakeStatus.NEED_UNWRAP:
                            // The underlying engine is starving so we need to feed it with more data.
                            // See https://github.com/netty/netty/pull/5039
                            ReadIfNeeded(ctx);
                            return;
                        default:
                            throw new InvalidOperationException(
                                    "Unknown handshake status: " + result.GetHandshakeStatus());
                    }
                }
            }
            outer_break: ;
        }
        finally
        {
            if (@out != null)
            {
                @out.Release();
            }

            if (inUnwrap)
            {
                SetState(STATE_NEEDS_FLUSH);
            }

            if (pendingUnencryptedWrites == null || pendingUnencryptedWrites.IsEmpty())
            {
                wrapPending = false;
            }
        }
    }

    private bool SuspendWrapIfNeeded(IChannelHandlerContext ctx)
    {
        if (resumeWrapFuture != null)
        {
            return true;
        }

        RemoveCompletedEncryptedWrites();
        if (pendingEncryptedBytes <= ctx.Channel().Config().GetWriteBufferHighWaterMark() ||
                IsStateSet(STATE_OUTBOUND_CLOSED) || (startTls && !IsStateSet(STATE_SENT_FIRST_MESSAGE)))
        {
            return false;
        }

        wrapPending = true;
        WaitForEncryptedWrite();
        return true;
    }

    private void RemoveCompletedEncryptedWrites()
    {
        while (pendingEncryptedWrites != null && pendingEncryptedWrites.TryPeek(out var write) &&
                write.Completion.IsCompleted)
        {
            pendingEncryptedWrites.Dequeue();
            pendingEncryptedBytes -= write.Bytes;
        }
    }

    private void WaitForEncryptedWrite()
    {
        resumeWrapFuture = pendingEncryptedWrites.Peek().Completion;
        AddListener(resumeWrapFuture, ResumeWrap);
    }

    private void ResumeWrap(Task completion)
    {
        if (resumeWrapFuture != completion || IsStateSet(STATE_PROCESS_TASK))
        {
            return;
        }

        if (!completion.IsCompletedSuccessfully)
        {
            resumeWrapFuture = null;
            pendingEncryptedWrites.Clear();
            pendingEncryptedBytes = 0;
            pendingUnencryptedWrites?.ReleaseAndFailAll(CauseOf(completion));
            return;
        }

        RemoveCompletedEncryptedWrites();
        if (pendingEncryptedBytes > ctx.Channel().Config().GetWriteBufferLowWaterMark())
        {
            WaitForEncryptedWrite();
            return;
        }

        resumeWrapFuture = null;
        if (pendingUnencryptedWrites == null || pendingUnencryptedWrites.IsEmpty())
        {
            return;
        }

        try
        {
            Flush(ctx);
        }
        catch (Exception e)
        {
            ExceptionCaught(ctx, e);
        }
    }

    // Writes deferred by backpressure must precede close_notify.
    private void CloseOutboundAndFlush(IChannelHandlerContext context, TaskCompletionSource promise)
    {
        if (wrapPending && pendingUnencryptedWrites != null && context.Channel().IsActive())
        {
            if (!IsStateSet(STATE_PROCESS_TASK))
            {
                resumeWrapFuture = null;
                int remaining;
                do
                {
                    remaining = pendingUnencryptedWrites.ReadableBytes();
                    Wrap(context, false);
                }
                while (pendingUnencryptedWrites != null && !pendingUnencryptedWrites.IsEmpty() &&
                        !IsStateSet(STATE_PROCESS_TASK) && pendingUnencryptedWrites.ReadableBytes() < remaining);
            }

            if (IsStateSet(STATE_PROCESS_TASK))
            {
                if (deferredCloseNotifyPromise == null)
                {
                    deferredCloseNotifyPromise = promise;
                }
                else
                {
                    Cascade(deferredCloseNotifyPromise.Task, promise);
                }

                return;
            }
        }

        resumeWrapFuture = null;
        EngineCloseOutbound();
        Flush(context, promise);
    }

    private void ContinueDeferredWrap()
    {
        if (IsStateSet(STATE_PROCESS_TASK))
        {
            return;
        }

        if (deferredCloseNotifyPromise != null)
        {
            TaskCompletionSource promise = deferredCloseNotifyPromise;
            deferredCloseNotifyPromise = null;
            try
            {
                CloseOutboundAndFlush(ctx, promise);
            }
            catch (Exception e)
            {
                promise.TrySetException(e);
                SetHandshakeFailure(ctx, e);
            }
        }
        else if (resumeWrapFuture?.IsCompleted == true)
        {
            ResumeWrap(resumeWrapFuture);
        }
    }

    /**
     * This method will not call
     * {@link #setHandshakeFailure(ChannelHandlerContext, Throwable, boolean, boolean, boolean)} or
     * {@link #setHandshakeFailure(ChannelHandlerContext, Throwable)}.
     * @return {@code true} if this method ends on {@link SSLEngineResult.HandshakeStatus#NOT_HANDSHAKING}.
     */
    private bool WrapNonAppData(IChannelHandlerContext ctx, bool inUnwrap)
    {
        ByteBuf @out = null;
        IByteBufAllocator alloc = ctx.Alloc();

        try
        {
            // Only continue to loop if the handler was not removed in the meantime.
            // See https://github.com/netty/netty/issues/5860
            while (!ctx.IsRemoved())
            {
                if (@out == null)
                {
                    // As this is called for the handshake we have no real idea how big the buffer needs to be.
                    // That said 2048 should give us enough room to include everything like ALPN / NPN data.
                    // If this is not enough we will increase the buffer in wrap(...).
                    @out = AllocateOutNetBuf(ctx, 2048, 1);
                }

                EngineResult result = Wrap(alloc, Unpooled.EmptyBuffer, @out);
                if (result.BytesProduced() > 0)
                {
                    AddListener(ctx.WriteAsync(@out), future =>
                    {
                        Exception cause = CauseOf(future);
                        if (cause != null)
                        {
                            SetHandshakeFailureTransportFailure(ctx, cause);
                        }
                    });

                    if (inUnwrap)
                    {
                        SetState(STATE_NEEDS_FLUSH);
                    }

                    @out = null;
                }

                HandshakeStatus status = result.GetHandshakeStatus();

                switch (status)
                {
                    case HandshakeStatus.FINISHED:
                        // We may be here because we read data and discovered the remote peer initiated a renegotiation
                        // and this write is to complete the new handshake. The user may have previously done a
                        // writeAndFlush which wasn't able to wrap data due to needing the pending handshake, so we
                        // attempt to wrap application data here if any is pending.
                        // Flush the final TLS 1.3 records before reporting handshake success. A peer that closes
                        // immediately can reset on a late ticket, causing Windows to discard queued close_notify
                        // data.
                        if (inUnwrap)
                        {
                            FlushIfNeeded(ctx);
                        }

                        if (SetHandshakeSuccess() && inUnwrap && !pendingUnencryptedWrites.IsEmpty())
                        {
                            Wrap(ctx, true);
                        }

                        return false;
                    case HandshakeStatus.NEED_TASK:
                        if (!RunDelegatedTasks(inUnwrap))
                        {
                            // We scheduled a task on the delegatingTaskExecutor, so stop processing as we will
                            // resume once the task completes.
                            goto outer_break;
                        }

                        break;
                    case HandshakeStatus.NEED_UNWRAP:
                        if (inUnwrap || UnwrapNonAppData(ctx) <= 0)
                        {
                            // If we asked for a wrap, the engine requested an unwrap, and we are in unwrap there is
                            // no use in trying to call wrap again because we have already attempted (or will after we
                            // return) to feed more data to the engine.
                            return false;
                        }

                        break;
                    case HandshakeStatus.NEED_WRAP:
                        break;
                    case HandshakeStatus.NOT_HANDSHAKING:
                        if (SetHandshakeSuccess() && inUnwrap && !pendingUnencryptedWrites.IsEmpty())
                        {
                            Wrap(ctx, true);
                        }

                        // Workaround for TLS False Start problem reported at:
                        // https://github.com/netty/netty/issues/1108#issuecomment-14266970
                        if (!inUnwrap)
                        {
                            UnwrapNonAppData(ctx);
                        }

                        return true;
                    default:
                        throw new InvalidOperationException("Unknown handshake status: " + result.GetHandshakeStatus());
                }

                // Check if did not produce any bytes and if so break out of the loop, but only if we did not process
                // a task as last action. It's fine to not produce any data as part of executing a task.
                if (result.BytesProduced() == 0 && status != HandshakeStatus.NEED_TASK)
                {
                    break;
                }
            }
            outer_break: ;
        }
        finally
        {
            if (@out != null)
            {
                @out.Release();
            }
        }

        return false;
    }

    private EngineResult WrapMultiple(IByteBufAllocator alloc, ByteBuf @in, ByteBuf @out)
    {
        EngineResult result = default;
        bool wrapped = false;

        do
        {
            int nextSliceSize = Math.Min(MAX_PLAINTEXT_LENGTH, @in.ReadableBytes());
            // This call over-estimates, because we are slicing and not every nioBuffer will be part of
            // every slice. We could improve the estimate by having an nioBufferCount(offset, length).
            int nextOutSize = CalculateRequiredOutBufSpace(nextSliceSize, 1);

            if (!@out.IsWritable(nextOutSize))
            {
                if (wrapped)
                {
                    // We underestimated the space needed to encrypt the entire in buf. Break out, and
                    // upstream will re-enqueue the buffer for later.
                    break;
                }

                // This shouldn't happen, as the out buf was properly sized for at least packetLength
                // prior to calling wrap.
                @out.EnsureWritable(nextOutSize);
            }

            ByteBuf wrapBuf = @in.ReadSlice(nextSliceSize);
            result = Wrap(alloc, wrapBuf, @out);
            wrapped = true;

            if (result.GetStatus() == Status.CLOSED)
            {
                // If the engine gets closed, we can exit out early. Otherwise, we'll do a full handling of
                // possible results once finished.
                break;
            }

            if (wrapBuf.IsReadable())
            {
                // There may be some left-over, in which case we can just pick it up next loop, so reset the original
                // reader index so its included again in the next slice.
                @in.ReaderIndex(@in.ReaderIndex() - wrapBuf.ReadableBytes());
            }

            if (result.BytesConsumed() == 0 && result.BytesProduced() == 0)
            {
                // Let the caller handle the handshake status before retrying this input.
                break;
            }
        } while (@in.ReadableBytes() > 0);

        return result;
    }

    private EngineResult Wrap(IByteBufAllocator alloc, ByteBuf @in, ByteBuf @out)
    {
        for (;;)
        {
            EngineResult result = EngineWrap(@in, @out);
            @in.SkipBytes(result.BytesConsumed());

            if (result.GetStatus() == Status.BUFFER_OVERFLOW)
            {
                @out.EnsureWritable(PACKET_BUFFER_SIZE);
            }
            else
            {
                return result;
            }
        }
    }

    public override void ChannelInactive(IChannelHandlerContext ctx)
    {
        bool handshakeFailed = CauseOf(handshakePromise.Task) != null;

        // Channel closed, we will generate 'ClosedChannelException' now.
        StacklessClosedChannelException exception = StacklessClosedChannelException.NewInstance(
                typeof(SslHandler), "channelInactive(ChannelHandlerContext)");

        // Add a suppressed exception if the handshake was not completed yet.
        if (IsStateSet(STATE_HANDSHAKE_STARTED) && !handshakePromise.Task.IsCompleted)
        {
            ThrowableUtil.AddSuppressed(exception, StacklessSSLHandshakeException.NewInstance(
                    "Connection closed while SSL/TLS handshake was in progress",
                    typeof(SslHandler), "channelInactive"));
        }

        // Make sure to release SSLEngine,
        // and notify the handshake future if the connection has been closed during handshake.
        SetHandshakeFailure(ctx, exception, !IsStateSet(STATE_OUTBOUND_CLOSED), IsStateSet(STATE_HANDSHAKE_STARTED),
                false);

        // Ensure we always notify the sslClosePromise as well
        NotifyClosePromise(exception);

        try
        {
            base.ChannelInactive(ctx);
        }
        catch (DecoderException e)
        {
            if (!handshakeFailed || !(e.InnerException is AuthenticationException))
            {
                // We only rethrow the exception if the handshake did not fail before channelInactive(...) was called
                // as otherwise this may produce duplicated failures as super.channelInactive(...) will also call
                // channelRead(...).
                //
                // See https://github.com/netty/netty/issues/10119
                throw;
            }
        }
    }

    public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
    {
        if (IgnoreException(cause))
        {
            // It is safe to ignore the 'connection reset by peer' or
            // 'broken pipe' error after sending close_notify.
            if (logger.IsDebugEnabled())
            {
                logger.Debug(
                        "{} Swallowing a harmless 'connection reset by peer / broken pipe' error that occurred " +
                        "while writing close_notify in response to the peer's close_notify", ctx.Channel(), cause);
            }

            // Close the connection explicitly just in case the transport
            // did not close the connection automatically.
            if (ctx.Channel().IsActive())
            {
                _ = ctx.CloseAsync();
            }
        }
        else
        {
            ctx.FireExceptionCaught(cause);
        }
    }

    /**
     * Checks if the given {@link Throwable} can be ignore and just "swallowed"
     *
     * When an ssl connection is closed a close_notify message is sent.
     * After that the peer also sends close_notify however, it's not mandatory to receive
     * the close_notify. The party who sent the initial close_notify can close the connection immediately
     * then the peer will get connection reset error.
     *
     */
    // SSLException is AuthenticationException, and the Transport reports socket errors as SocketException, which is
    // not an IOException (src/Netty.NET.Transport/Channels/Nio/AbstractNioByteChannel.cs closes on both), so both
    // count as IOException.
    private bool IgnoreException(Exception t)
    {
        if (!(t is AuthenticationException) && (t is IOException || t is SocketException) &&
                sslClosePromise.Task.IsCompleted)
        {
            string message = t.Message;

            // first try to match connection reset / broke peer based on the regex. This is the fastest way
            // but may fail on different jdk impls or OS's
            if (message != null && IGNORABLE_ERROR_MESSAGE.IsMatch(message))
            {
                return true;
            }

            if (t is SocketException socketException &&
                    (socketException.SocketErrorCode == SocketError.ConnectionReset ||
                     socketException.SocketErrorCode == SocketError.ConnectionAborted))
            {
                return true;
            }
        }

        return false;
    }

    /**
     * Returns {@code true} if the given {@link ByteBuf} is encrypted. Be aware that this method
     * will not increase the readerIndex of the given {@link ByteBuf}.
     *
     * @param   buffer
     *                  The {@link ByteBuf} to read from. Be aware that it must have at least 5 bytes to read,
     *                  otherwise it will throw an {@link IllegalArgumentException}.
     * @return encrypted
     *                  {@code true} if the {@link ByteBuf} is encrypted, {@code false} otherwise.
     * @param probeSSLv2
     *                  {@code true} if the input {@code buffer} might be SSLv2. If {@code true} is used this
     *                  methods might produce false-positives in some cases so it's strongly suggested to
     *                  use {@code false}.
     * @throws IllegalArgumentException
     *                  Is thrown if the given {@link ByteBuf} has not at least 5 bytes to read.
     */
    public static bool IsEncrypted(ByteBuf buffer, bool probeSSLv2)
    {
        if (buffer.ReadableBytes() < SslUtils.SSL_RECORD_HEADER_LENGTH)
        {
            throw new ArgumentException(
                    "buffer must have at least " + SslUtils.SSL_RECORD_HEADER_LENGTH + " readable bytes");
        }

        return SslUtils.GetEncryptedPacketLength(buffer, buffer.ReaderIndex(), probeSSLv2) != SslUtils.NOT_ENCRYPTED;
    }

    private void DecodeJdkCompatible(IChannelHandlerContext ctx, ByteBuf @in)
    {
        int packetLength = this.packetLength;
        // If we calculated the length of the current SSL record before, use that information.
        if (packetLength > 0)
        {
            if (@in.ReadableBytes() < packetLength)
            {
                return;
            }
        }
        else
        {
            // Get the packet length and wait until we get a packets worth of data to unwrap.
            int readableBytes = @in.ReadableBytes();
            if (readableBytes < SslUtils.SSL_RECORD_HEADER_LENGTH)
            {
                return;
            }

            packetLength = SslUtils.GetEncryptedPacketLength(@in, @in.ReaderIndex(), true);
            if (packetLength == SslUtils.NOT_ENCRYPTED)
            {
                // Not an SSL/TLS packet
                NotSslRecordException e = new NotSslRecordException(
                        "not an SSL/TLS record: " + ByteBufUtil.HexDump(@in));
                @in.SkipBytes(@in.ReadableBytes());

                // First fail the handshake promise as we may need to have access to the SSLEngine which may
                // be released because the user will remove the SslHandler in an exceptionCaught(...) implementation.
                SetHandshakeFailure(ctx, e);

                throw e;
            }

            if (packetLength == SslUtils.NOT_ENOUGH_DATA)
            {
                return;
            }

            Debug.Assert(packetLength > 0);

            if (packetLength > readableBytes)
            {
                // wait until the whole packet can be read
                this.packetLength = packetLength;
                return;
            }
        }

        // Reset the state of this class so we can get the length of the next packet. We assume the entire packet will
        // be consumed by the SSLEngine.
        this.packetLength = 0;

        try
        {
            int bytesConsumed = Unwrap(ctx, @in, packetLength);
            if (bytesConsumed != packetLength && !EngineIsInboundDone())
            {
                // The JDK equivalent of getEncryptedPacketLength has some optimizations and can behave slightly
                // differently to ours, but this should always be a sign of bad input data.
                throw new NotSslRecordException();
            }
        }
        catch (Exception cause)
        {
            HandleUnwrapThrowable(ctx, cause);
        }
    }

    private void HandleUnwrapThrowable(IChannelHandlerContext ctx, Exception cause)
    {
        try
        {
            // We should attempt to notify the handshake failure before writing any pending data. If we are in unwrap
            // and failed during the handshake process, and we attempt to wrap, then promises will fail, and if
            // listeners immediately close the Channel then we may end up firing the handshake event after the Channel
            // has been closed.
            if (handshakePromise.TrySetException(cause))
            {
                ctx.FireUserEventTriggered(new SslHandshakeCompletionEvent(cause));
            }

            // Let's check if the handler was removed in the meantime and so pendingUnencryptedWrites is null.
            if (pendingUnencryptedWrites != null)
            {
                resumeWrapFuture = null;
                SetState(STATE_OUTBOUND_CLOSED);
                // We need to flush one time as there may be an alert that we should send to the remote peer because
                // of the SSLException reported here.
                WrapAndFlush(ctx);
            }
        }
        catch (AuthenticationException ex)
        {
            logger.Debug("SSLException during trying to call SSLEngine.wrap(...)" +
                    " because of an previous SSLException, ignoring...", ex);
        }
        finally
        {
            // ensure we always flush and close the channel.
            SetHandshakeFailure(ctx, cause, true, false, true);
        }

        // CLR: ExceptionDispatchInfo.Throw rethrows the original exception unchanged as PlatformDependent.throwException
        // does (https://learn.microsoft.com/dotnet/api/system.runtime.exceptionservices.exceptiondispatchinfo.throw), as
        // Transport ChannelHandlerMask does.
        ExceptionDispatchInfo.Throw(cause);
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf @in, IList<object> @out)
    {
        if (IsStateSet(STATE_PROCESS_TASK))
        {
            return;
        }

        if (openSslEngine == null || openSslEngine.JdkCompatibilityMode)
        {
            DecodeJdkCompatible(ctx, @in);
        }
        else
        {
            DecodeNonJdkCompatible(ctx, @in);
        }
    }

    private void DecodeNonJdkCompatible(IChannelHandlerContext ctx, ByteBuf @in)
    {
        try
        {
            Unwrap(ctx, @in, @in.ReadableBytes());
        }
        catch (Exception cause)
        {
            HandleUnwrapThrowable(ctx, cause);
        }
    }

    public override void ChannelReadComplete(IChannelHandlerContext ctx)
    {
        ChannelReadComplete0(ctx);
    }

    private void ChannelReadComplete0(IChannelHandlerContext ctx)
    {
        // Discard bytes of the cumulation buffer if needed.
        DiscardSomeReadBytes();

        FlushIfNeeded(ctx);
        ReadIfNeeded(ctx);

        ClearState(STATE_FIRE_CHANNEL_READ);
        ctx.FireChannelReadComplete();
    }

    private void ReadIfNeeded(IChannelHandlerContext ctx)
    {
        // If handshake is not finished yet, we need more data.
        if (!ctx.Channel().Config().IsAutoRead() &&
                (!IsStateSet(STATE_FIRE_CHANNEL_READ) || !handshakePromise.Task.IsCompleted))
        {
            // No auto-read used and no message passed through the ChannelPipeline or the handshake was not complete
            // yet, which means we need to trigger the read to ensure we not encounter any stalls.
            ctx.Read();
        }
    }

    private void FlushIfNeeded(IChannelHandlerContext ctx)
    {
        if (IsStateSet(STATE_NEEDS_FLUSH))
        {
            ForceFlush(ctx);
        }
    }

    /**
     * Calls {@link SSLEngine#unwrap(ByteBuffer, ByteBuffer)} with an empty buffer to handle handshakes, etc.
     */
    private int UnwrapNonAppData(IChannelHandlerContext ctx)
    {
        return Unwrap(ctx, Unpooled.EmptyBuffer, 0);
    }

    /**
     * Unwraps inbound SSL records.
     */
    private int Unwrap(IChannelHandlerContext ctx, ByteBuf packet, int length)
    {
        int originalLength = length;
        bool wrapLater = false;
        bool notifyClosure = false;
        bool executedRead = false;
        ByteBuf decodeOut = Allocate(ctx, Math.Min(length, MAX_PLAINTEXT_LENGTH));

        try
        {
            // Only continue to loop if the handler was not removed in the meantime.
            // See https://github.com/netty/netty/issues/5860
            do
            {
                EngineResult result = EngineUnwrap(packet, length, decodeOut);
                Status status = result.GetStatus();
                HandshakeStatus handshakeStatus = result.GetHandshakeStatus();
                int produced = result.BytesProduced();
                int consumed = result.BytesConsumed();

                // Skip bytes now in case unwrap is called in a re-entry scenario. For example LocalChannel.read()
                // may entry this method in a re-entry fashion and if the peer is writing into a shared buffer we may
                // unwrap the same data multiple times.
                packet.SkipBytes(consumed);
                length -= consumed;

                // The expected sequence of events is:
                // 1. Notify of handshake success
                // 2. fireChannelRead for unwrapped data
                if (handshakeStatus == HandshakeStatus.FINISHED || handshakeStatus == HandshakeStatus.NOT_HANDSHAKING)
                {
                    wrapLater |= (decodeOut.IsReadable() ?
                            SetHandshakeSuccessUnwrapMarkReentry() : SetHandshakeSuccess()) ||
                            handshakeStatus == HandshakeStatus.FINISHED ||
                            // We need to check if pendingUnecryptedWrites is null as the SslHandler
                            // might have been removed in the meantime.
                            (pendingUnencryptedWrites != null  && !pendingUnencryptedWrites.IsEmpty());
                }

                // Dispatch decoded data after we have notified of handshake success. If this method has been invoked
                // in a re-entry fashion we execute a task on the executor queue to process after the stack unwinds
                // to preserve order of events.
                if (decodeOut.IsReadable())
                {
                    SetState(STATE_FIRE_CHANNEL_READ);

                    if (IsStateSet(STATE_UNWRAP_REENTRY))
                    {
                        executedRead = true;
                        ExecuteChannelRead(ctx, decodeOut);
                    }
                    else
                    {
                        ctx.FireChannelRead(decodeOut);
                    }

                    decodeOut = null;
                }

                if (status == Status.CLOSED)
                {
                    notifyClosure = true; // notify about the CLOSED state of the SSLEngine. See #137
                }
                else if (status == Status.BUFFER_OVERFLOW)
                {
                    if (decodeOut != null)
                    {
                        decodeOut.Release();
                    }

                    int applicationBufferSize = GetApplicationBufferSize();
                    // Allocate a new buffer which can hold all the rest data and loop again.
                    // It may happen that applicationBufferSize < produced while there is still more to unwrap, in this
                    // case we will just allocate a new buffer with the capacity of applicationBufferSize and call
                    // unwrap again.
                    int pending = openSslEngine?.SslPending() ?? 0;
                    int guess = applicationBufferSize < produced ? applicationBufferSize : applicationBufferSize - produced;
                    decodeOut = Allocate(ctx, pending > 0 ? pending : guess);
                    continue;
                }

                if (handshakeStatus == HandshakeStatus.NEED_TASK)
                {
                    bool pending = RunDelegatedTasks(true);
                    if (!pending)
                    {
                        // We scheduled a task on the delegatingTaskExecutor, so stop processing as we will
                        // resume once the task completes.
                        //
                        // We break out of the loop only and do NOT return here as we still may need to notify
                        // about the closure of the SSLEngine.
                        wrapLater = false;
                        break;
                    }
                }
                else if (handshakeStatus == HandshakeStatus.NEED_WRAP)
                {
                    // If the wrap operation transitions the status to NOT_HANDSHAKING and there is no more data to
                    // unwrap then the next call to unwrap will not produce any data. We can avoid the potentially
                    // costly unwrap operation and break out of the loop.
                    if (WrapNonAppData(ctx, true) && length == 0)
                    {
                        break;
                    }
                }

                if (status == Status.BUFFER_UNDERFLOW ||
                        // If we processed NEED_TASK we should try again even we did not consume or produce anything.
                        handshakeStatus != HandshakeStatus.NEED_TASK && (consumed == 0 && produced == 0 ||
                                (length == 0 && handshakeStatus == HandshakeStatus.NOT_HANDSHAKING)))
                {
                    if (handshakeStatus == HandshakeStatus.NEED_UNWRAP)
                    {
                        // The underlying engine is starving so we need to feed it with more data.
                        // See https://github.com/netty/netty/pull/5039
                        ReadIfNeeded(ctx);
                    }

                    break;
                }
                else if (decodeOut == null)
                {
                    decodeOut = Allocate(ctx, Math.Min(length, MAX_PLAINTEXT_LENGTH));
                }
            } while (!ctx.IsRemoved());

            if (IsStateSet(STATE_FLUSHED_BEFORE_HANDSHAKE) && handshakePromise.Task.IsCompleted)
            {
                // We need to call wrap(...) in case there was a flush done before the handshake completed to ensure
                // we do not stale.
                //
                // See https://github.com/netty/netty/pull/2437
                ClearState(STATE_FLUSHED_BEFORE_HANDSHAKE);
                wrapLater = true;
            }

            if (wrapLater)
            {
                Wrap(ctx, true);
            }
        }
        finally
        {
            if (decodeOut != null)
            {
                decodeOut.Release();
            }

            if (notifyClosure)
            {
                if (executedRead)
                {
                    ExecuteNotifyClosePromise(ctx);
                }
                else
                {
                    NotifyClosePromise(null);
                }
            }
        }

        return originalLength - length;
    }

    private bool SetHandshakeSuccessUnwrapMarkReentry()
    {
        // setHandshakeSuccess calls out to external methods which may trigger re-entry. We need to preserve ordering of
        // fireChannelRead for decodeOut relative to re-entry data.
        bool setReentryState = !IsStateSet(STATE_UNWRAP_REENTRY);
        if (setReentryState)
        {
            SetState(STATE_UNWRAP_REENTRY);
        }

        try
        {
            return SetHandshakeSuccess();
        }
        finally
        {
            // It is unlikely this specific method will be re-entry because handshake completion is infrequent, but just
            // in case we only clear the state if we set it in the first place.
            if (setReentryState)
            {
                ClearState(STATE_UNWRAP_REENTRY);
            }
        }
    }

    private void ExecuteNotifyClosePromise(IChannelHandlerContext ctx)
    {
        try
        {
            ctx.Executor().Execute(() => NotifyClosePromise(null));
        }
        catch (RejectedExecutionException e)
        {
            NotifyClosePromise(e);
        }
    }

    private void ExecuteChannelRead(IChannelHandlerContext ctx, ByteBuf decodedOut)
    {
        try
        {
            ctx.Executor().Execute(() => ctx.FireChannelRead(decodedOut));
        }
        catch (RejectedExecutionException)
        {
            decodedOut.Release();
            throw;
        }
    }

    // CLR: SSLEngine.getDelegatedTask() has no SslStream counterpart: SslStream runs its certificate callbacks and
    // cryptography inline. NEED_TASK means that SslStream went on asynchronously (it neither waits for input nor has
    // output), so the "task" is SslStream's own continuation: as with an offloaded delegated task, processing stops
    // here and the SslTasksRunner resumes on the event loop once SslStream makes progress.
    private bool RunDelegatedTasks(bool inUnwrap)
    {
        if (openSslEngine != null)
        {
            for (;;)
            {
                var runner = GetTaskRunner(inUnwrap);
                int resumeLater = 0;
                Action task = openSslEngine.GetDelegatedTask(() =>
                {
                    if (Interlocked.Exchange(ref resumeLater, 1) != 0)
                    {
                        runner.Run();
                    }
                });
                if (task == null)
                {
                    return true;
                }

                SetState(STATE_PROCESS_TASK);
                try
                {
                    if (delegatedTaskExecutor == ImmediateExecutor.INSTANCE ||
                        delegatedTaskExecutor is IEventExecutor executor && executor.InEventLoop())
                    {
                        task();
                    }
                    else
                    {
                        delegatedTaskExecutor.Execute(task);
                    }

                    // Either completion ran inline, or it must resume on the channel executor.
                    if (Interlocked.Exchange(ref resumeLater, 1) == 0)
                    {
                        return false;
                    }
                }
                catch
                {
                    ClearState(STATE_PROCESS_TASK);
                    throw;
                }

                ClearState(STATE_PROCESS_TASK);
            }
        }

        ExecuteDelegatedTask(inUnwrap);
        return false;
    }

    private SslTasksRunner GetTaskRunner(bool inUnwrap)
    {
        return inUnwrap ? sslTaskRunnerForUnwrap : sslTaskRunner;
    }

    private void ExecuteDelegatedTask(bool inUnwrap)
    {
        ExecuteDelegatedTask(GetTaskRunner(inUnwrap));
    }

    private void ExecuteDelegatedTask(SslTasksRunner task)
    {
        SetState(STATE_PROCESS_TASK);

        try
        {
            Volatile.Write(ref waitingTaskRunner, task);

            if (EngineGetHandshakeStatus() != HandshakeStatus.NEED_TASK &&
                    Interlocked.CompareExchange(ref waitingTaskRunner, null, task) == task)
            {
                task.Run();
            }
        }
        catch (RejectedExecutionException)
        {
            ClearState(STATE_PROCESS_TASK);
            throw;
        }
    }

    /**
     * {@link Runnable} that will be scheduled on the {@code delegatedTaskExecutor} and will take care
     * of resume work on the {@link EventExecutor} once the task was executed.
     */
    private sealed class SslTasksRunner
    {
        private readonly SslHandler handler;
        private readonly bool inUnwrap;
        private readonly Action resumeOnEventExecutor;

        internal SslTasksRunner(SslHandler handler, bool inUnwrap)
        {
            this.handler = handler;
            this.inUnwrap = inUnwrap;
            resumeOnEventExecutor = ResumeOnEventExecutor;
        }

        // Handle errors which happened during task processing.
        private void TaskError(Exception e)
        {
            IChannelHandlerContext ctx = handler.ctx;

            if (inUnwrap)
            {
                // As the error happened while the task was scheduled as part of unwrap(...) we also need to ensure
                // we fire it through the pipeline as inbound error to be consistent with what we do in decode(...).
                //
                // This will also ensure we fail the handshake future and flush all produced data.
                try
                {
                    handler.HandleUnwrapThrowable(ctx, e);
                }
                catch (Exception cause)
                {
                    SafeExceptionCaught(cause);
                }
            }
            else
            {
                handler.SetHandshakeFailure(ctx, e);
                handler.ForceFlush(ctx);
            }
        }

        // Try to call exceptionCaught(...)
        private void SafeExceptionCaught(Exception cause)
        {
            IChannelHandlerContext ctx = handler.ctx;

            try
            {
                handler.ExceptionCaught(ctx, WrapIfNeeded(cause));
            }
            catch (Exception error)
            {
                ctx.FireExceptionCaught(error);
            }
        }

        private Exception WrapIfNeeded(Exception cause)
        {
            if (!inUnwrap)
            {
                // If we are not in unwrap(...) we can just rethrow without wrapping at all.
                return cause;
            }

            // As the exception would have been triggered by an inbound operation we will need to wrap it in a
            // DecoderException to mimic what a decoder would do when decode(...) throws.
            return cause is DecoderException ? cause : new DecoderException(cause);
        }

        private void TryDecodeAgain()
        {
            IChannelHandlerContext ctx = handler.ctx;

            try
            {
                handler.ChannelRead(ctx, Unpooled.EmptyBuffer);
            }
            catch (Exception cause)
            {
                SafeExceptionCaught(cause);
            }
            finally
            {
                // As we called channelRead(...) we also need to call channelReadComplete(...) which
                // will ensure we either call ctx.fireChannelReadComplete() or will trigger a ctx.read() if
                // more data is needed.
                handler.ChannelReadComplete0(ctx);
            }
        }

        /**
         * Executed after the wrapped {@code task} was executed via {@code delegatedTaskExecutor} to resume work
         * on the {@link EventExecutor}.
         */
        private void ResumeOnEventExecutor()
        {
            IChannelHandlerContext ctx = handler.ctx;
            Debug.Assert(ctx.Executor().InEventLoop());
            handler.ClearState(STATE_PROCESS_TASK);
            Interlocked.Exchange(ref handler.resumeScheduled, 0);

            try
            {
                HandshakeStatus status = handler.EngineGetHandshakeStatus();

                switch (status)
                {
                    // There is another task that needs to be executed and offloaded to the delegatingTaskExecutor as
                    // a result of this. Let's reschedule....
                    case HandshakeStatus.NEED_TASK:
                        handler.ExecuteDelegatedTask(this);

                        break;

                    // The handshake finished, lets notify about the completion of it and resume processing.
                    case HandshakeStatus.FINISHED:
                    // Not handshaking anymore, lets notify about the completion if not done yet and resume processing.
                    case HandshakeStatus.NOT_HANDSHAKING:
                        handler.SetHandshakeSuccess(); // NOT_HANDSHAKING -> workaround for android skipping FINISHED state.

                        try
                        {
                            // Lets call wrap to ensure we produce the alert if there is any pending and also to
                            // ensure we flush any queued data..
                            handler.Wrap(ctx, inUnwrap);
                        }
                        catch (Exception e)
                        {
                            TaskError(e);
                            return;
                        }

                        if (inUnwrap)
                        {
                            // If we were in the unwrap call when the task was processed we should also try to unwrap
                            // non app data first as there may not anything left in the inbound buffer to process.
                            handler.UnwrapNonAppData(ctx);
                        }

                        // Flush now as we may have written some data as part of the wrap call.
                        handler.ForceFlush(ctx);

                        TryDecodeAgain();
                        break;

                    // We need more data so lets try to unwrap first and then call decode again which will feed us
                    // with buffered data (if there is any).
                    case HandshakeStatus.NEED_UNWRAP:
                        try
                        {
                            handler.UnwrapNonAppData(ctx);
                        }
                        catch (AuthenticationException e)
                        {
                            handler.HandleUnwrapThrowable(ctx, e);
                            return;
                        }

                        TryDecodeAgain();
                        break;

                    // To make progress we need to call SSLEngine.wrap(...) which may produce more output data
                    // that will be written to the Channel.
                    case HandshakeStatus.NEED_WRAP:
                        try
                        {
                            if (!handler.WrapNonAppData(ctx, false) && inUnwrap)
                            {
                                // The handshake finished in wrapNonAppData(...), we need to try call
                                // unwrapNonAppData(...) as we may have some alert that we should read.
                                //
                                // This mimics what we would do when we are calling this method while in unwrap(...).
                                handler.UnwrapNonAppData(ctx);
                            }

                            // Flush now as we may have written some data as part of the wrap call.
                            handler.ForceFlush(ctx, taskOutput: handler.openSslEngine != null);
                        }
                        catch (Exception e)
                        {
                            TaskError(e);
                            return;
                        }

                        // Now try to feed in more data that we have buffered.
                        TryDecodeAgain();
                        break;

                    default:
                        // Should never reach here as we handle all cases.
                        throw new InvalidOperationException();
                }
            }
            catch (Exception cause)
            {
                SafeExceptionCaught(cause);
            }
        }

        internal void RunComplete()
        {
            IEventExecutor executor = handler.ctx.Executor();
            if (executor.IsShuttingDown())
            {
                // The executor is already shutting down, just return.
                return;
            }

            // Jump back on the EventExecutor. We do this even if we are already on the EventLoop to guard against
            // reentrancy issues. Failing to do so could lead to the situation of tryDecode(...) be called and so
            // channelRead(...) while still in the decode loop. In this case channelRead(...) might release the input
            // buffer if its empty which would then result in an IllegalReferenceCountException when we try to continue
            // decoding.
            //
            // See https://github.com/netty/netty-tcnative/issues/680
            executor.Execute(resumeOnEventExecutor);
        }

        internal void Run()
        {
            try
            {
                RunComplete();
            }
            catch (Exception cause)
            {
                HandleException(cause);
            }
        }

        private void HandleException(Exception cause)
        {
            IChannelHandlerContext ctx = handler.ctx;
            IEventExecutor executor = ctx.Executor();
            if (executor.InEventLoop())
            {
                handler.ClearState(STATE_PROCESS_TASK);
                SafeExceptionCaught(cause);
            }
            else
            {
                try
                {
                    executor.Execute(() =>
                    {
                        handler.ClearState(STATE_PROCESS_TASK);
                        SafeExceptionCaught(cause);
                    });
                }
                catch (RejectedExecutionException)
                {
                    handler.ClearState(STATE_PROCESS_TASK);
                    // the context itself will handle the rejected exception when try to schedule the operation so
                    // ignore the RejectedExecutionException
                    ctx.FireExceptionCaught(cause);
                }
            }
        }
    }

    /**
     * Notify all the handshake futures about the successfully handshake
     * @return {@code true} if {@link #handshakePromise} was set successfully and a {@link SslHandshakeCompletionEvent}
     * was fired. {@code false} otherwise.
     */
    // The SslStream status is derived from the handshake Task, so success also requires that Task to have completed
    // successfully (an engine closed before or after a failed handshake also reports NOT_HANDSHAKING).
    private bool SetHandshakeSuccess()
    {
        // Our control flow may invoke this method multiple times for a single FINISHED event. For example
        // wrapNonAppData may drain pendingUnencryptedWrites in wrap which transitions to handshake from FINISHED to
        // NOT_HANDSHAKING which invokes setHandshakeSuccess, and then wrapNonAppData also directly invokes this method.
        bool notified = false;

        if (!handshakePromise.Task.IsCompleted && EngineHandshakeSucceeded())
        {
            EngineEnsureReading();
            notified = handshakePromise.TrySetResult(ctx.Channel());
        }

        if (notified)
        {
            if (logger.IsDebugEnabled())
            {
                logger.Debug(
                        "{} HANDSHAKEN: protocol:{} cipher suite:{}",
                        ctx.Channel(),
                        openSslEngine == null ? engine.SslProtocol.ToString() : openSslEngine.GetSession().GetProtocol(),
                        openSslEngine == null ? engine.NegotiatedCipherSuite.ToString() : openSslEngine.GetSession().GetCipherSuite());
            }

            ctx.FireUserEventTriggered(SslHandshakeCompletionEvent.SUCCESS);
        }

        if (IsStateSet(STATE_READ_DURING_HANDSHAKE))
        {
            ClearState(STATE_READ_DURING_HANDSHAKE);

            if (!ctx.Channel().Config().IsAutoRead())
            {
                ctx.Read();
            }
        }

        return notified;
    }

    /**
     * Notify all the handshake futures about the failure during the handshake.
     */
    private void SetHandshakeFailure(IChannelHandlerContext ctx, Exception cause)
    {
        SetHandshakeFailure(ctx, cause, true, true, false);
    }

    /**
     * Notify all the handshake futures about the failure during the handshake.
     */
    private void SetHandshakeFailure(IChannelHandlerContext ctx, Exception cause, bool closeInbound,
                                     bool notify, bool alwaysFlushAndClose)
    {
        try
        {
            // Release all resources such as internal buffers that SSLEngine is managing.
            SetState(STATE_OUTBOUND_CLOSED);
            EngineCloseOutbound();

            if (closeInbound)
            {
                try
                {
                    EngineCloseInbound();
                }
                catch (AuthenticationException e)
                {
                    // Preserve the original handshake failure. See https://github.com/netty/netty/issues/1340
                    if (logger.IsDebugEnabled() && !e.Message.Contains("possible truncation attack") &&
                        !e.Message.Contains("closing inbound before receiving peer's close_notify"))
                    {
                        logger.Debug("{} SSLEngine.closeInbound() raised an exception.", ctx.Channel(), e);
                    }
                }
            }

            if (handshakePromise.TrySetException(cause) || alwaysFlushAndClose)
            {
                SslUtils.HandleHandshakeFailure(ctx, cause, notify);
            }
        }
        finally
        {
            // Ensure we remove and fail all pending writes in all cases and so release memory quickly.
            ReleaseAndFailAll(ctx, cause);
        }
    }

    private void SetHandshakeFailureTransportFailure(IChannelHandlerContext ctx, Exception cause)
    {
        // If TLS control frames fail to write we are in an unknown state and may become out of
        // sync with our peer. We give up and close the channel. This will also take care of
        // cleaning up any outstanding state (e.g. handshake promise, queued unencrypted data).
        try
        {
            AuthenticationException transportFailure = new AuthenticationException("failure when writing TLS control frames", cause);
            ReleaseAndFailAll(ctx, transportFailure);

            if (handshakePromise.TrySetException(transportFailure))
            {
                ctx.FireUserEventTriggered(new SslHandshakeCompletionEvent(transportFailure));
            }
        }
        finally
        {
            _ = ctx.CloseAsync();
        }
    }

    private void ReleaseAndFailAll(IChannelHandlerContext ctx, Exception cause)
    {
        if (pendingUnencryptedWrites != null)
        {
            pendingUnencryptedWrites.ReleaseAndFailAll(cause);
        }
    }

    private void NotifyClosePromise(Exception cause)
    {
        if (cause == null)
        {
            if (sslClosePromise.TrySetResult(ctx.Channel()))
            {
                ctx.FireUserEventTriggered(SslCloseCompletionEvent.SUCCESS);
            }
        }
        else
        {
            if (sslClosePromise.TrySetException(cause))
            {
                ctx.FireUserEventTriggered(new SslCloseCompletionEvent(cause));
            }
        }
    }

    // CLR: A channel that is not active returns the Task of the next handler's disconnect/close; otherwise a
    // TaskCompletionSource stands for the promise and is completed with TrySet* only, which is what
    // PromiseNotifier.cascade(false, ctx.newPromise(), promise) provides, so safeClose(...) completes it directly.
    // A Task cannot be cancelled by its consumer, so the cascade's cancellation propagation has no counterpart.
    private Task CloseOutboundAndChannel(
            IChannelHandlerContext ctx, CancellationToken cancellationToken, bool disconnect)
    {
        SetState(STATE_OUTBOUND_CLOSED);

        if (!ctx.Channel().IsActive())
        {
            EngineCloseOutbound();
            if (disconnect)
            {
                return ctx.DisconnectAsync(cancellationToken);
            }
            else
            {
                return ctx.CloseAsync(cancellationToken);
            }
        }

        TaskCompletionSource promise = NewUserPromise();
        TaskCompletionSource closeNotifyPromise = NewPromise();

        try
        {
            CloseOutboundAndFlush(ctx, closeNotifyPromise);
        }
        finally
        {
            if (!IsStateSet(STATE_CLOSE_NOTIFY))
            {
                SetState(STATE_CLOSE_NOTIFY);
                // It's important that we do not pass the original ChannelPromise to safeClose(...) as when flush(....)
                // throws an Exception it will be propagated to the AbstractChannelHandlerContext which will try
                // to fail the promise because of this. This will then fail as it was already completed by
                // safeClose(...). We create a new ChannelPromise and try to notify the original ChannelPromise
                // once it is complete. If we fail to do so we just ignore it as in this case it was failed already
                // because of a propagated Exception.
                //
                // See https://github.com/netty/netty/issues/5931
                SafeClose(ctx, closeNotifyPromise.Task, promise);
            }
            else
            {
                // / We already handling the close_notify so just attach the promise to the sslClosePromise.
                AddListener(sslClosePromise.Task, f => promise.TrySetResult());
            }
        }

        return promise.Task;
    }

    private void Flush(IChannelHandlerContext ctx, TaskCompletionSource promise)
    {
        if (pendingUnencryptedWrites != null)
        {
            pendingUnencryptedWrites.Add(Unpooled.EmptyBuffer, promise);
        }
        else
        {
            promise.TrySetException(NewPendingWritesNullException());
        }

        Flush(ctx);
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        this.ctx = ctx;
        listenerScheduler = new EventExecutorTaskScheduler(() => ctx.Executor());
        IChannel channel = ctx.Channel();
        pendingUnencryptedWrites = new PendingWritesQueue(this, channel, 16, WantsDirectBuffer);

        // CLR: Channel.Unsafe is folded into AbstractChannel, whose OutboundBuffer is unsafe().outboundBuffer()
        // (as IdleStateHandler reads it). setOpensslEngineSocketFd(...) only serves the library-not-ported OpenSSL
        // engine.
        bool fastOpen = channel.Config().TryGetOption(ChannelOption.TCP_FASTOPEN_CONNECT, out bool fastOpenValue) &&
                fastOpenValue;
        bool active = channel.IsActive();
        if (active || fastOpen)
        {
            // Explicitly flush the handshake only if the channel is already active.
            // With TCP Fast Open, we write to the outbound buffer before the TCP connect is established.
            // The buffer will then be flushed as part of establishing the connection, saving us a round-trip.
            StartHandshakeProcessing(active);
            // If we weren't able to include client_hello in the TCP SYN (e.g. no token, disabled at the OS) we have to
            // flush pending data in the outbound buffer later in channelActive().
            ChannelOutboundBuffer outboundBuffer;
            if (fastOpen && ((outboundBuffer = (channel as AbstractChannel)?.OutboundBuffer()) == null ||
                    outboundBuffer.TotalPendingWriteBytes() > 0))
            {
                SetState(STATE_NEEDS_FLUSH);
            }
        }
    }

    private sealed class PendingWritesQueue : SslHandlerCoalescingBufferQueue
    {
        private readonly SslHandler handler;

        internal PendingWritesQueue(SslHandler handler, IChannel channel, int initSize, bool wantsDirectBuffer)
            : base(channel, initSize, wantsDirectBuffer)
        {
            this.handler = handler;
        }

        protected override int WrapDataSize()
        {
            return handler.wrapDataSize;
        }
    }

    private void StartHandshakeProcessing(bool flushAtEnd)
    {
        if (!IsStateSet(STATE_HANDSHAKE_STARTED))
        {
            SetState(STATE_HANDSHAKE_STARTED);

            if (EngineGetUseClientMode())
            {
                // Begin the initial handshake.
                // channelActive() event has been fired already, which means this.channelActive() will
                // not be invoked. We have to initialize here instead.
                Handshake(flushAtEnd);
            }

            ApplyHandshakeTimeout();
        }
        else if (IsStateSet(STATE_NEEDS_FLUSH))
        {
            ForceFlush(ctx);
        }
    }

    /**
     * Performs TLS renegotiation.
     */
    public Task<IChannel> RenegotiateAsync()
    {
        IChannelHandlerContext ctx = this.ctx;
        if (ctx == null)
        {
            throw new InvalidOperationException();
        }

        return RenegotiateAsync(NewChannelPromise());
    }

    /**
     * Performs TLS renegotiation.
     */
    // In client mode beginHandshake() fails (see EngineBeginHandshake).
    public Task<IChannel> RenegotiateAsync(TaskCompletionSource<IChannel> promise)
    {
        ObjectUtil.CheckNotNull(promise, "promise");

        IChannelHandlerContext ctx = this.ctx;
        if (ctx == null)
        {
            throw new InvalidOperationException();
        }

        IEventExecutor executor = ctx.Executor();
        if (!executor.InEventLoop())
        {
            executor.Execute(() => RenegotiateOnEventLoop(promise));
            return promise.Task;
        }

        RenegotiateOnEventLoop(promise);
        return promise.Task;
    }

    private void RenegotiateOnEventLoop(TaskCompletionSource<IChannel> newHandshakePromise)
    {
        TaskCompletionSource<IChannel> oldHandshakePromise = handshakePromise;
        if (!oldHandshakePromise.Task.IsCompleted)
        {
            // There's no need to handshake because handshake is in progress already.
            // Merge the new promise into the old one.
            _ = oldHandshakePromise.Task.ContinueWith(static (f, p) => ((TaskCompletionSource<IChannel>) p).TrySetFromTask(f),
                    newHandshakePromise, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
        }
        else
        {
            handshakePromise = newHandshakePromise;
            Handshake(true);
            ApplyHandshakeTimeout();
        }
    }

    /**
     * Performs TLS (re)negotiation.
     * @param flushAtEnd Set to {@code true} if the outbound buffer should be flushed (written to the network) at the
     *                  end. Set to {@code false} if the handshake will be flushed later, e.g. as part of TCP Fast Open
     *                  connect.
     */
    private void Handshake(bool flushAtEnd)
    {
        if (EngineGetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING)
        {
            // Not all SSLEngine implementations support calling beginHandshake multiple times while a handshake
            // is in progress. See https://github.com/netty/netty/issues/4718.
            return;
        }
        if (handshakePromise.Task.IsCompleted)
        {
            // If the handshake is done already lets just return directly as there is no need to trigger it again.
            // This can happen if the handshake(...) was triggered before we called channelActive(...) by a
            // flush() that was triggered by a ChannelFutureListener that was added to the ChannelFuture returned
            // from the connect(...) method. In this case we will see the flush() happen before we had a chance to
            // call fireChannelActive() on the pipeline.
            return;
        }

        // Begin handshake.
        IChannelHandlerContext ctx = this.ctx;

        try
        {
            EngineBeginHandshake();
            WrapNonAppData(ctx, false);
        }
        catch (Exception e)
        {
            SetHandshakeFailure(ctx, e);
        }
        finally
        {
            if (flushAtEnd)
            {
                ForceFlush(ctx);
            }
        }
    }

    private void ApplyHandshakeTimeout()
    {
        TaskCompletionSource<IChannel> localHandshakePromise = this.handshakePromise;

        // Set timeout if necessary.
        long handshakeTimeoutMillis = Volatile.Read(ref this.handshakeTimeoutMillis);
        if (handshakeTimeoutMillis <= 0 || localHandshakePromise.Task.IsCompleted)
        {
            return;
        }

        IChannelHandlerContext ctx = this.ctx;
        CancellationTokenSource timeoutFuture = new CancellationTokenSource();
        _ = ctx.Executor().ScheduleAsync(() =>
        {
            if (localHandshakePromise.Task.IsCompleted)
            {
                return;
            }

            AuthenticationException exception =
                    new SslHandshakeTimeoutException("handshake timed out after " + handshakeTimeoutMillis + "ms");

            try
            {
                if (localHandshakePromise.TrySetException(exception))
                {
                    SslUtils.HandleHandshakeFailure(ctx, exception, true);
                }
            }
            finally
            {
                ReleaseAndFailAll(ctx, exception);
            }
        }, TimeSpan.FromMilliseconds(handshakeTimeoutMillis), timeoutFuture.Token);

        // Cancel the handshake timeout when handshake is finished.
        AddListener(localHandshakePromise.Task, f => timeoutFuture.Cancel());
    }

    private void ForceFlush(IChannelHandlerContext ctx, bool taskOutput = false)
    {
        if (flushingTaskOutput)
        {
            // SslStream can reply inline on a shared LocalChannel loop. Flush0 ignores nested flushes.
            // TryDecodeAgain calls ChannelReadComplete0 after the outer flush has returned.
            SetState(STATE_NEEDS_FLUSH);
            return;
        }

        ClearState(STATE_NEEDS_FLUSH);
        flushingTaskOutput = taskOutput;
        try
        {
            ctx.Flush();
        }
        finally
        {
            flushingTaskOutput = false;
        }
    }

    /**
     * Issues an initial TLS handshake once connected when used in client-mode
     */
    public override void ChannelActive(IChannelHandlerContext ctx)
    {
        if (!startTls)
        {
            StartHandshakeProcessing(true);
        }

        ctx.FireChannelActive();
    }

    private void SafeClose(
            IChannelHandlerContext ctx, Task flushFuture,
            TaskCompletionSource promise)
    {
        if (!ctx.Channel().IsActive())
        {
            AddCloseListener(ctx.CloseAsync(), promise);
            return;
        }

        CancellationTokenSource timeoutFuture;

        if (!flushFuture.IsCompleted)
        {
            long closeNotifyTimeout = Volatile.Read(ref closeNotifyFlushTimeoutMillis);
            if (closeNotifyTimeout > 0)
            {
                // Force-close the connection if close_notify is not fully sent in time.
                timeoutFuture = new CancellationTokenSource();
                _ = ctx.Executor().ScheduleAsync(() =>
                {
                    // May be done in the meantime as cancel(...) is only best effort.
                    if (!flushFuture.IsCompleted)
                    {
                        logger.Warn("{} Last write attempt timed out; force-closing the connection.",
                                ctx.Channel());
                        AddCloseListener(ctx.CloseAsync(), promise);
                    }
                }, TimeSpan.FromMilliseconds(closeNotifyTimeout), timeoutFuture.Token);
            }
            else
            {
                timeoutFuture = null;
            }
        }
        else
        {
            timeoutFuture = null;
        }

        // Close the connection if close_notify is sent in time.
        AddListener(flushFuture, f =>
        {
            if (timeoutFuture != null)
            {
                timeoutFuture.Cancel();
            }

            long closeNotifyReadTimeout = Volatile.Read(ref closeNotifyReadTimeoutMillis);
            if (closeNotifyReadTimeout <= 0)
            {
                // Trigger the close in all cases to make sure the promise is notified
                // See https://github.com/netty/netty/issues/2358
                AddCloseListener(ctx.CloseAsync(), promise);
            }
            else
            {
                CancellationTokenSource closeNotifyReadTimeoutFuture;

                if (!sslClosePromise.Task.IsCompleted)
                {
                    closeNotifyReadTimeoutFuture = new CancellationTokenSource();
                    _ = ctx.Executor().ScheduleAsync(() =>
                    {
                        if (!sslClosePromise.Task.IsCompleted)
                        {
                            logger.Debug(
                                    "{} did not receive close_notify in {}ms; force-closing the connection.",
                                    ctx.Channel(), closeNotifyReadTimeout);

                            // Do the close now...
                            AddCloseListener(ctx.CloseAsync(), promise);
                        }
                    }, TimeSpan.FromMilliseconds(closeNotifyReadTimeout), closeNotifyReadTimeoutFuture.Token);
                }
                else
                {
                    closeNotifyReadTimeoutFuture = null;
                }

                // Do the close once the we received the close_notify.
                AddListener(sslClosePromise.Task, future =>
                {
                    if (closeNotifyReadTimeoutFuture != null)
                    {
                        closeNotifyReadTimeoutFuture.Cancel();
                    }

                    AddCloseListener(ctx.CloseAsync(), promise);
                });
            }
        });
    }

    private void AddCloseListener(Task future, TaskCompletionSource promise)
    {
        // We notify the promise in the ChannelPromiseNotifier as there is a "race" where the close(...) call
        // by the timeoutFuture and the close call in the flushFuture listener will be called. Because of
        // this we need to use trySuccess() and tryFailure(...) as otherwise we can cause an
        // IllegalStateException.
        // Also we not want to log if the notification happens as this is expected in some cases.
        // See https://github.com/netty/netty/issues/5598
        Cascade(future, promise);
    }

    /**
     * Always prefer a direct buffer when it's pooled, so that we reduce the number of memory copies
     * in {@link OpenSslEngine}.
     */
    private ByteBuf Allocate(IChannelHandlerContext ctx, int capacity)
    {
        IByteBufAllocator alloc = ctx.Alloc();

        if (WantsDirectBuffer)
        {
            return alloc.DirectBuffer(capacity);
        }
        else
        {
            return alloc.Buffer(capacity);
        }
    }

    /**
     * Allocates an outbound network buffer for {@link SSLEngine#wrap(ByteBuffer, ByteBuffer)} which can encrypt
     * the specified amount of pending bytes.
     */
    private ByteBuf AllocateOutNetBuf(IChannelHandlerContext ctx, int pendingBytes, int numComponents)
    {
        int size = CalculateOutNetBufSize(pendingBytes, numComponents);
        return WantsDirectBuffer ? ctx.Alloc().DirectBuffer(size) : ctx.Alloc().HeapBuffer(size);
    }

    internal int MaxWrapOverhead()
    {
        return openSslEngine?.MaxWrapOverhead() ?? maxWrapOverhead;
    }

    internal int MaxEncryptedPacketLength()
    {
        return MAX_PLAINTEXT_LENGTH + MaxWrapOverhead();
    }

    // SslStream exposes the negotiated suite but not SSL_get_max_seal_overhead.
    private void CalculateMaxWrapOverhead()
    {
        if (engine.SslProtocol == AuthSslProtocols.Tls13)
        {
            // RFC 8446 section 5.2 includes padding in the record expansion limit.
            maxWrapOverhead = SslUtils.SSL_RECORD_HEADER_LENGTH + 256;
        }
        else if (engine.SslProtocol == AuthSslProtocols.Tls12 && engine.NegotiatedCipherSuite is
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384 or
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384 or
                TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_GCM_SHA384 or
                TlsCipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_RSA_WITH_AES_256_GCM_SHA384)
        {
            // RFC 5288 section 3 uses an explicit nonce and a GCM authentication tag.
            maxWrapOverhead = SslUtils.SSL_RECORD_HEADER_LENGTH + 8 + 16;
        }
        else
        {
            maxWrapOverhead = PACKET_BUFFER_SIZE - MAX_PLAINTEXT_LENGTH;
        }
    }

    internal int CalculateOutNetBufSize(int plaintextLength, int numComponents)
    {
        if (openSslEngine != null)
        {
            return openSslEngine.CalculateOutNetBufSize(plaintextLength, numComponents);
        }

        return (int) Math.Min(int.MaxValue, plaintextLength + (long) MaxWrapOverhead() * numComponents);
    }

    private int CalculateRequiredOutBufSpace(int pendingBytes, int numComponents)
    {
        if (openSslEngine != null)
        {
            return openSslEngine.CalculateMaxLengthForWrap(pendingBytes, numComponents);
        }

        return Math.Min(MaxEncryptedPacketLength(), CalculateOutNetBufSize(pendingBytes, numComponents));
    }

    private bool IsStateSet(int bit)
    {
        return (state & bit) == bit;
    }

    private void SetState(int bit)
    {
        state |= bit;
    }

    private void ClearState(int bit)
    {
        state &= ~bit;
        if ((bit & STATE_PROCESS_TASK) != 0 && (deferredCloseNotifyPromise != null ||
                resumeWrapFuture?.IsCompleted == true) && ctx.Executor().InEventLoop())
        {
            try
            {
                ctx.Executor().Execute(ContinueDeferredWrap);
            }
            catch (RejectedExecutionException)
            {
                // Channel shutdown fails any remaining writes.
            }
        }
    }

    // A Task has no executor and no blocking-wait check, and the listeners of this handler are scheduled on
    // listenerScheduler.
    private static TaskCompletionSource<IChannel> NewChannelPromise()
    {
        return new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // ---- CLR-only helpers -----------------------------------------------------------------------------------------

    private EventExecutorTaskScheduler listenerScheduler;

    private static TaskCompletionSource NewPromise()
    {
        return new TaskCompletionSource();
    }

    private static TaskCompletionSource NewUserPromise()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // CLR: future.addListener(listener) on this handler's state: a continuation on listenerScheduler (Common's
    // EventExecutorTaskScheduler over ctx.Executor), which runs it at once on the event loop and otherwise hands it to
    // the executor (DefaultPromise.notifyListeners policy).
    private void AddListener(Task future, Action<Task> listener)
    {
        _ = future.ContinueWith(listener, CancellationToken.None, TaskContinuationOptions.None, listenerScheduler);
    }

    private void Cascade(Task future, TaskCompletionSource promise)
    {
        if (future.IsCompleted)
        {
            promise.TrySetFromTask(future);
        }
        else
        {
            _ = future.ContinueWith(static (f, p) => ((TaskCompletionSource) p).TrySetFromTask(f), promise,
                    CancellationToken.None, TaskContinuationOptions.None, listenerScheduler);
        }
    }

    private static Exception CauseOf(Task future)
    {
        if (future.IsFaulted)
        {
            return future.Exception.InnerException;
        }

        return future.IsCanceled ? new TaskCanceledException(future) : null;
    }

    private static long ToMillis(TimeSpan duration)
    {
        return duration.Ticks / TimeSpan.TicksPerMillisecond;
    }

    private static Regex CompileJavaPattern(string pattern)
    {
        StringBuilder regex = new StringBuilder(@"\A(?:");

        foreach (char c in pattern)
        {
            if (c == '.')
            {
                regex.Append(@"[^\n\r\u0085\u2028\u2029]");
            }
            else if (c >= 'a' && c <= 'z')
            {
                regex.Append('[').Append(c).Append(char.ToUpperInvariant(c)).Append(']');
            }
            else
            {
                regex.Append(c);
            }
        }

        return new Regex(regex.Append(@")\z").ToString(), RegexOptions.CultureInvariant);
    }

    // ---- CLR: the SSLEngine calls on SslStream ---------------------------------------------------------------------
    //
    // SSLEngine.wrap/unwrap are EngineWrap/EngineUnwrap, beginHandshake() EngineBeginHandshake, getHandshakeStatus()
    // EngineGetHandshakeStatus, closeOutbound()/closeInbound()/isInboundDone() EngineCloseOutbound/EngineCloseInbound/
    // EngineIsInboundDone and getUseClientMode() EngineGetUseClientMode. The handshake is
    // AuthenticateAsClientAsync/AuthenticateAsServerAsync(options) ("If the authentication fails, you receive a
    // AuthenticationException, and this SslStream is no longer useable",
    // https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream.authenticateasclientasync?view=net-10.0),
    // started where Java calls beginHandshake() or, as SSLEngine.wrap()/unwrap() "will implicitly call this method if
    // handshaking has not already begun" (https://docs.oracle.com/en/java/javase/17/docs/api/java.base/javax/net/ssl/SSLEngine.html),
    // by the first EngineWrap/EngineUnwrap. After the handshake one SslStream.ReadAsync is kept outstanding; a pushed
    // record completes it inline with the decrypted bytes or with 0, "When there is no more data to be read"
    // (https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream.readasync?view=net-10.0), which is the
    // peer's close_notify (SSLEngineResult.Status.CLOSED). Application data goes through SslStream.WriteAsync, which may
    // not be called "until you have successfully authenticated" and not while another write is in progress
    // (https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream.writeasync?view=net-10.0), so a wrap
    // during a handshake consumes nothing, as an SSLEngine does; closeOutbound() is SslStream.ShutdownAsync ("Shuts down
    // this SslStream", https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream.shutdownasync?view=net-10.0),
    // which writes close_notify. The status of a result is derived from SslStream's state: output waiting in the
    // mediation stream or an unreported failure is NEED_WRAP, a handshake that waits for a record NEED_UNWRAP, a
    // handshake that went on asynchronously NEED_TASK, and a handshake Task that completed successfully is reported
    // FINISHED once. Failures are thrown once by the call that observes them, as SSLException from wrap/unwrap;
    // SslStream's IOExceptions of a read or write are wrapped in AuthenticationException (SSLException), since the
    // mediation stream itself never fails.
    //
    // SslStream continues inline only where the completing thread may run continuations: "if the current thread has a
    // non-null SynchronizationContext or a non-default scheduler, then we better not run arbitrary continuations here"
    // (AwaitTaskContinuation.IsValidLocationForInlining,
    // https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/TaskContinuation.cs).
    // RunEngine therefore clears a SynchronizationContext for the call
    // (https://learn.microsoft.com/en-us/dotnet/api/system.threading.synchronizationcontext.setsynchronizationcontext?view=net-10.0)
    // and, inside a Task of another scheduler (e.g. a listener on EventExecutorTaskScheduler), runs the call in a Task
    // on the default scheduler with Task.RunSynchronously, "on the TaskScheduler provided"
    // (https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.runsynchronously?view=net-10.0).

    internal enum Status
    {
        BUFFER_UNDERFLOW,
        BUFFER_OVERFLOW,
        OK,
        CLOSED,
    }

    internal enum HandshakeStatus
    {
        NOT_HANDSHAKING,
        FINISHED,
        NEED_TASK,
        NEED_WRAP,
        NEED_UNWRAP,
    }

    // The result of EngineWrap/EngineUnwrap, as SSLEngineResult.
    internal readonly struct EngineResult
    {
        private readonly Status status;
        private readonly HandshakeStatus handshakeStatus;
        private readonly int bytesConsumed;
        private readonly int bytesProduced;

        internal EngineResult(Status status, HandshakeStatus handshakeStatus, int bytesConsumed, int bytesProduced)
        {
            this.status = status;
            this.handshakeStatus = handshakeStatus;
            this.bytesConsumed = bytesConsumed;
            this.bytesProduced = bytesProduced;
        }

        internal Status GetStatus()
        {
            return status;
        }

        internal HandshakeStatus GetHandshakeStatus()
        {
            return handshakeStatus;
        }

        internal int BytesConsumed()
        {
            return bytesConsumed;
        }

        internal int BytesProduced()
        {
            return bytesProduced;
        }
    }

    private bool protocolsConfigured;
    private readonly SslClientAuthenticationOptions clientOptions;
    private readonly SslServerAuthenticationOptions serverOptions;
    private X509Certificate2[] peerCertificates;
    private readonly MediationStream mediation;
    private readonly Action onEngineProgress;
    private Task handshakeOperation;
    private bool handshakeFinishedReported;
    private int maxWrapOverhead = PACKET_BUFFER_SIZE - MAX_PLAINTEXT_LENGTH;
    private bool initialHandshakeDone;
    private volatile int applicationBufferSize = MAX_PLAINTEXT_LENGTH;
    private string negotiatedApplicationProtocol;
    private byte[] readBuffer;
    private ReadOnlyMemory<byte> pendingPlaintext;
    private int recordHeaderBytes;
    private int recordPayloadRemaining;
    private ValueTask<int> readOperation;
    private bool readOutstanding;
    private CancellationTokenSource readCancellation;
    private ValueTask writeOperation;
    private bool writeOutstanding;
    private ByteBuf writeRetained;
    private Task shutdownOperation;
    private bool engineInboundDone;
    private bool engineOutboundClosed;
    private bool engineClosed;
    private bool engineDisposed;
    private bool engineFailureReported;
    private Exception engineFailure;
    private volatile int engineThread;
    private SslTasksRunner waitingTaskRunner;
    private int resumeScheduled;

    private TResult RunEngine<TState, TResult>(TState state, Func<TState, TResult> call)
    {
        int previousThread = engineThread;
        engineThread = Environment.CurrentManagedThreadId;
        SynchronizationContext context = SynchronizationContext.Current;
        bool resetContext = context != null && context.GetType() != typeof(SynchronizationContext);
        if (resetContext)
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        try
        {
            if (TaskScheduler.Current == TaskScheduler.Default)
            {
                return call(state);
            }

            Task<TResult> inline = new Task<TResult>(static s =>
            {
                (Func<TState, TResult> c, TState st) = ((Func<TState, TResult>, TState)) s;
                return c(st);
            }, (call, state));
            inline.RunSynchronously(TaskScheduler.Default);

            return inline.GetAwaiter().GetResult();
        }
        finally
        {
            if (resetContext)
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }

            engineThread = previousThread;
        }
    }

    // SSLEngine.getUseClientMode().
    private bool EngineGetUseClientMode()
    {
        return openSslEngine?.GetUseClientMode() ?? (clientOptions != null);
    }

    // SSLEngine.beginHandshake(): the first handshake, or a renegotiation of the server.
    private void EngineBeginHandshake()
    {
        if (openSslEngine != null)
        {
            openSslEngine.BeginHandshake();
            return;
        }

        if (engineClosed)
        {
            return;
        }
        if (handshakeOperation != null && !EngineHandshakeSucceeded())
        {
            return;
        }
        if (handshakeOperation != null && clientOptions != null)
        {
            throw new NotSupportedException(
                    "SslStream cannot start a renegotiation in client mode (only NegotiateClientCertificateAsync of a " +
                    "server is available)");
        }

        bool renegotiation = handshakeOperation != null;
        handshakeFinishedReported = false;

        try
        {
            if (renegotiation)
            {
                // NegotiateClientCertificateAsync reads, and SslStream allows one read at a time.
                // Platform limit: application data that the peer sends before it answers the renegotiation fails it on
                // TLS 1.2 (SslStream throws "Received data during renegotiation.") and is not delivered on TLS 1.3
                // (measured), as SslStream's RenegotiateAsync rejects it only below TLS 1.3, where "it is not possible
                // to distinguish between late Handshake and Application Data"
                // (https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.Security/src/System/Net/Security/SslStream.IO.cs).
                if (engine.RemoteCertificate != null)
                {
                    // The client certificate is known already (also from a resumed session): there is nothing to
                    // negotiate, and NegotiateClientCertificateAsync would throw InvalidOperationException ("Remote
                    // certificate is already available.", measured), so the renegotiation completes at once.
                    handshakeOperation = Task.CompletedTask;
                }
                else
                {
                    EngineCancelRead();
                    handshakeOperation = RunEngine(this, static h => h.EngineNegotiateClientCertificate());
                }
            }
            else
            {
                // An empty Netty protocol list disables all versions. Raw SslStream options use None for OS defaults.
                if (protocolsConfigured &&
                    (clientOptions?.EnabledSslProtocols ?? serverOptions.EnabledSslProtocols) == AuthSslProtocols.None)
                {
                    throw new AuthenticationException("No enabled SSL/TLS protocols.");
                }

                handshakeOperation = RunEngine(this, static h => h.clientOptions != null ?
                        h.engine.AuthenticateAsClientAsync(h.clientOptions) :
                        h.engine.AuthenticateAsServerAsync(h.serverOptions));
            }
        }
        catch (Exception e)
        {
            // A usage exception is thrown at once; it is the handshake failure (reported by this throw).
            handshakeOperation = Task.FromException(e);
            engineFailureReported = true;
            engineClosed = true;
            throw;
        }

        _ = handshakeOperation.ContinueWith(static (t, s) =>
        {
            _ = t.Exception;
            ((SslHandler) s).OnEngineProgress();
        }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // NegotiateClientCertificateAsync is SupportedOSPlatform freebsd, linux and windows.
    private Task EngineNegotiateClientCertificate()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            return engine.NegotiateClientCertificateAsync();
        }

        throw new PlatformNotSupportedException(
                "SslStream.NegotiateClientCertificateAsync is not supported on this platform");
    }

    private bool EngineHandshakeSucceeded()
    {
        return openSslEngine?.IsHandshakeFinished() ?? (handshakeOperation != null && handshakeOperation.IsCompletedSuccessfully);
    }

    // SSLEngine.getHandshakeStatus().
    internal HandshakeStatus EngineGetHandshakeStatus()
    {
        if (openSslEngine != null)
        {
            return openSslEngine.GetHandshakeStatus();
        }

        if (handshakeOperation == null || engineDisposed)
        {
            return HandshakeStatus.NOT_HANDSHAKING;
        }
        if (mediation.HasOutput() || EngineCheckFailure() != null)
        {
            return HandshakeStatus.NEED_WRAP;
        }
        // An application write that waits for a renegotiation: the wrap loops must wait for input, not spin.
        if ((!handshakeOperation.IsCompleted || EngineWritePending()) && !engineClosed)
        {
            return mediation.IsReadPending() ? HandshakeStatus.NEED_UNWRAP : HandshakeStatus.NEED_TASK;
        }

        return HandshakeStatus.NOT_HANDSHAKING;
    }

    // The handshake status of a wrap/unwrap result: FINISHED once when the handshake Task completed successfully.
    private HandshakeStatus EngineResultHandshakeStatus()
    {
        if (!handshakeFinishedReported && EngineHandshakeSucceeded() && !mediation.HasOutput() && !engineClosed)
        {
            CalculateMaxWrapOverhead();
            handshakeFinishedReported = true;
            return HandshakeStatus.FINISHED;
        }

        return EngineGetHandshakeStatus();
    }

    // SSLEngine.closeOutbound(): close_notify through SslStream.ShutdownAsync once the handshake succeeded.
    internal void EngineCloseOutbound()
    {
        if (openSslEngine != null)
        {
            openSslEngine.CloseOutbound();
            return;
        }

        if (engineOutboundClosed)
        {
            return;
        }

        engineOutboundClosed = true;
        if (!initialHandshakeDone || engineClosed)
        {
            return;
        }

        try
        {
            shutdownOperation = RunEngine(this, static h => h.engine.ShutdownAsync());
            _ = shutdownOperation.ContinueWith(static (t, s) =>
            {
                _ = t.Exception;
                ((SslHandler) s).OnEngineProgress();
            }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception e)
        {
            logger.Debug("SslStream.ShutdownAsync() raised an exception.", e);
        }
    }

    // SSLEngine.closeInbound().
    private void EngineCloseInbound()
    {
        if (openSslEngine != null)
        {
            openSslEngine.CloseInbound();
            return;
        }

        engineInboundDone = true;
    }

    // SSLEngine.isInboundDone().
    internal bool EngineIsInboundDone()
    {
        return openSslEngine?.IsInboundDone() ?? (engineInboundDone || engineClosed);
    }

    internal bool EngineIsOutboundDone()
    {
        return openSslEngine?.IsOutboundDone() ?? (engineOutboundClosed && (engineDisposed || !mediation.HasOutput()));
    }

    internal int GetApplicationBufferSize()
    {
        return openSslEngine?.GetSession().GetApplicationBufferSize() ?? applicationBufferSize;
    }

    private void TryExpandApplicationBufferSize(int packetLengthDataOnly)
    {
        if (packetLengthDataOnly > MAX_PLAINTEXT_LENGTH && applicationBufferSize != MAX_RECORD_SIZE)
        {
            applicationBufferSize = MAX_RECORD_SIZE;
        }
    }

    internal EngineResult EngineUnwrap(ReadOnlySpan<ByteBuf> srcs, ReadOnlySpan<ByteBuf> dsts,
            bool jdkCompatibilityMode = true)
    {
        if (dsts.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(dsts));
        }

        CompositeByteBuf output = Unpooled.CompositeBuffer(dsts.Length);
        try
        {
            foreach (ByteBuf dst in dsts)
            {
                ArgumentNullException.ThrowIfNull(dst);
                output.AddComponent(dst.RetainedSlice(dst.WriterIndex(), dst.WritableBytes()));
            }

            EngineResult result = EngineUnwrap(srcs, output, jdkCompatibilityMode);
            int remaining = output.WriterIndex();
            foreach (ByteBuf dst in dsts)
            {
                int count = Math.Min(remaining, dst.WritableBytes());
                dst.WriterIndex(dst.WriterIndex() + count);
                remaining -= count;
                if (remaining == 0)
                {
                    break;
                }
            }

            return result;
        }
        finally
        {
            output.Release();
        }
    }

    internal EngineResult EngineUnwrap(ReadOnlySpan<ByteBuf> srcs, ByteBuf @out, bool jdkCompatibilityMode = true)
    {
        if (srcs.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(srcs));
        }

        // Keep the source ranges as separate components, including empty buffers with plaintext left to drain.
        CompositeByteBuf input = Unpooled.CompositeBuffer(srcs.Length);
        try
        {
            foreach (ByteBuf src in srcs)
            {
                ArgumentNullException.ThrowIfNull(src);
                input.AddComponent(src.Retain(), true);
            }

            EngineResult result = EngineUnwrap(input, input.ReadableBytes(), @out, jdkCompatibilityMode);
            int remaining = result.BytesConsumed();
            foreach (ByteBuf src in srcs)
            {
                int count = Math.Min(remaining, src.ReadableBytes());
                src.SkipBytes(count);
                remaining -= count;
                if (remaining == 0)
                {
                    break;
                }
            }

            return result;
        }
        finally
        {
            input.Release();
        }
    }

    // The channel decoder supplies one record. Non-JDK unwrap can also supply partial or multiple records.
    internal EngineResult EngineUnwrap(ByteBuf @in, int len, ByteBuf @out, bool jdkCompatibilityMode = true)
    {
        if (openSslEngine != null)
        {
            var output = @out.AsMemory(@out.WriterIndex(), @out.WritableBytes());
            EngineResult result;
            // The input BIO only reads these segments, including read-only ByteBuf views.
            if (@in.TryGetReadOnlyMemory(@in.ReaderIndex(), len, out var input))
            {
                result = openSslEngine.Unwrap(MemoryMarshal.AsMemory(input), output.Span);
            }
            else
            {
                var segments = new List<Memory<byte>>();
                foreach (var segment in @in.AsReadOnlySequence(@in.ReaderIndex(), len))
                {
                    segments.Add(MemoryMarshal.AsMemory(segment));
                }

                result = openSslEngine.Unwrap(segments.ToArray(), 0, segments.Count, [output], 0, 1);
            }

            @out.WriterIndex(@out.WriterIndex() + result.BytesProduced());
            return result;
        }

        if (engineClosed || engineInboundDone)
        {
            return new EngineResult(Status.CLOSED, EngineGetHandshakeStatus(), 0, 0);
        }

        if (handshakeOperation == null)
        {
            EngineBeginHandshake();
        }

        bool singleRecord = jdkCompatibilityMode || !handshakeFinishedReported;
        EngineEnsureReading();
        int produced = EngineHarvestReads(@out, singleRecord);
        EngineThrowIfFailed();

        // Check the record before handing it to SslStream, which cannot undo a read on overflow.
        if (singleRecord && len > 0)
        {
            if (len < SslUtils.SSL_RECORD_HEADER_LENGTH)
            {
                return new EngineResult(Status.BUFFER_UNDERFLOW, EngineGetHandshakeStatus(), 0, produced);
            }

            int packetLength = SslUtils.GetEncryptedPacketLength(@in, @in.ReaderIndex(), true);
            if (packetLength == SslUtils.NOT_ENCRYPTED)
            {
                throw new NotSslRecordException("not an SSL/TLS record");
            }

            int packetLengthDataOnly = packetLength - SslUtils.SSL_RECORD_HEADER_LENGTH;
            int capacity = @out.WritableBytes();
            if (packetLengthDataOnly > capacity)
            {
                if (packetLengthDataOnly > MAX_RECORD_SIZE)
                {
                    throw new AuthenticationException("Illegal packet length: " + packetLengthDataOnly + " > " +
                            GetApplicationBufferSize());
                }

                // Only the plaintext must fit, regardless of the cipher overhead.
                if (Math.Min(packetLengthDataOnly, MAX_PLAINTEXT_LENGTH) > capacity)
                {
                    TryExpandApplicationBufferSize(packetLengthDataOnly);
                    return new EngineResult(Status.BUFFER_OVERFLOW, EngineGetHandshakeStatus(), 0, produced);
                }
            }

            if (packetLength == SslUtils.NOT_ENOUGH_DATA || len < packetLength)
            {
                return new EngineResult(Status.BUFFER_UNDERFLOW, EngineGetHandshakeStatus(), 0, produced);
            }

            len = packetLength;
        }
        else if (!singleRecord && produced == 0 && !engineInboundDone)
        {
            if (len == 0 && pendingPlaintext.IsEmpty)
            {
                return new EngineResult(Status.BUFFER_UNDERFLOW, EngineGetHandshakeStatus(), 0, 0);
            }

            if (!@out.IsWritable())
            {
                return new EngineResult(Status.BUFFER_OVERFLOW, EngineGetHandshakeStatus(), 0, 0);
            }
        }

        int consumed = 0;
        while (consumed < len && (singleRecord || @out.IsWritable()) && !engineInboundDone)
        {
            int index = @in.ReaderIndex() + consumed;
            int count = singleRecord ? len : NextRecordChunk(@in, index, len - consumed);
            RunEngine((this, @in, index, count), static s =>
            {
                s.Item1.mediation.Push(s.Item2, s.index, s.count);
                return true;
            });
            consumed += count;

            EngineThrowIfFailed();
            EngineEnsureReading();
            produced += EngineHarvestReads(@out, singleRecord);
            EngineThrowIfFailed();
        }

        Status status = engineInboundDone ? Status.CLOSED :
                pendingPlaintext.IsEmpty ? Status.OK : Status.BUFFER_OVERFLOW;
        return new EngineResult(status, EngineResultHandshakeStatus(), consumed, produced);
    }

    // SslStream cannot give back ciphertext once read. Feed at most one record before checking output space.
    private int NextRecordChunk(ByteBuf input, int index, int length)
    {
        // The last two header bytes encode the payload length and may arrive in separate calls.
        int header = Math.Min(length, SslUtils.SSL_RECORD_HEADER_LENGTH - recordHeaderBytes);
        for (int i = 0; i < header; i++)
        {
            if (recordHeaderBytes >= SslUtils.SSL_RECORD_HEADER_LENGTH - 2)
            {
                recordPayloadRemaining = (recordPayloadRemaining << 8) | input.GetByte(index + i);
            }

            recordHeaderBytes++;
        }

        if (recordHeaderBytes < SslUtils.SSL_RECORD_HEADER_LENGTH)
        {
            return header;
        }

        int payload = Math.Min(length - header, recordPayloadRemaining);
        recordPayloadRemaining -= payload;
        if (recordPayloadRemaining == 0)
        {
            recordHeaderBytes = 0;
        }

        return header + payload;
    }

    // SSLEngine.wrap(ByteBuffer[], ByteBuffer): the records SslStream wrote (handshake, alerts, close_notify) come first,
    // then the application data of in once the handshake succeeded. The consumed bytes are skipped by the caller.
    internal EngineResult EngineWrap(ByteBuf @in, ByteBuf @out, bool jdkCompatibilityMode = true)
    {
        if (openSslEngine != null)
        {
            var output = @out.AsMemory(@out.WriterIndex(), @out.WritableBytes());
            EngineResult result;
            if (@in.TryGetReadOnlyMemory(@in.ReaderIndex(), @in.ReadableBytes(), out var input))
            {
                result = openSslEngine.Wrap(input.Span, output);
            }
            else
            {
                var segments = new List<ReadOnlyMemory<byte>>();
                foreach (var segment in @in.ReadableSequence)
                {
                    segments.Add(segment);
                }

                result = openSslEngine.Wrap(segments.ToArray(), 0, segments.Count, output);
            }

            @out.WriterIndex(@out.WriterIndex() + result.BytesProduced());
            return result;
        }

        return EngineWrap(new ReadOnlySpan<ByteBuf>(in @in), @out, jdkCompatibilityMode);
    }

    internal EngineResult EngineWrap(ReadOnlySpan<ByteBuf> srcs, ByteBuf @out, bool jdkCompatibilityMode = true)
    {
        bool singleRecord = jdkCompatibilityMode || !handshakeFinishedReported;
        if (handshakeOperation == null && !engineClosed)
        {
            EngineBeginHandshake();
        }

        EngineEnsureReading();
        EngineThrowIfFailed();

        // Reserve room for the two-byte TLS alert and its record overhead before draining close_notify.
        int required = engineOutboundClosed ? CalculateRequiredOutBufSpace(2, 1) : 1;
        if (!@out.IsWritable(required) && mediation.HasOutput())
        {
            return new EngineResult(Status.BUFFER_OVERFLOW, HandshakeStatus.NEED_WRAP, 0, 0);
        }

        int produced = mediation.DrainOutput(@out);
        if (engineClosed || EngineIsOutboundDone())
        {
            return new EngineResult(Status.CLOSED, EngineResultHandshakeStatus(), 0, produced);
        }

        int consumed = 0;

        // During a renegotiation of this server SslStream holds its write side (WriteAsync throws
        // NotSupportedException, measured), so application data waits as during an SSLEngine handshake.
        if (EngineHandshakeSucceeded() && !EngineWritePending())
        {
            if (singleRecord)
            {
                int srcsLen = 0;
                foreach (ByteBuf src in srcs)
                {
                    ArgumentNullException.ThrowIfNull(src);
                    if (srcsLen == MAX_PLAINTEXT_LENGTH)
                    {
                        // Keep checking the remaining entries for null.
                        continue;
                    }

                    srcsLen += Math.Min(src.ReadableBytes(), MAX_PLAINTEXT_LENGTH - srcsLen);
                }

                if (srcsLen > 0 && !@out.IsWritable(CalculateRequiredOutBufSpace(srcsLen, 1)))
                {
                    return new EngineResult(Status.BUFFER_OVERFLOW, EngineGetHandshakeStatus(), 0, produced);
                }
            }

            foreach (ByteBuf src in srcs)
            {
                ArgumentNullException.ThrowIfNull(src);
                int remaining = src.ReadableBytes();
                if (remaining == 0)
                {
                    continue;
                }

                int length = Math.Min(remaining, MAX_PLAINTEXT_LENGTH);
                if (!singleRecord)
                {
                    // DrainOutput advances the writer index, so WritableBytes already excludes bytes produced.
                    int availableCapacityForWrap = @out.WritableBytes() - MaxWrapOverhead();
                    if (availableCapacityForWrap <= 0)
                    {
                        return new EngineResult(Status.BUFFER_OVERFLOW, EngineGetHandshakeStatus(), consumed, produced);
                    }

                    length = Math.Min(length, availableCapacityForWrap);
                }

                EngineWriteApplicationData(src, length);
                EngineThrowIfFailed();
                consumed += length;
                produced += mediation.DrainOutput(@out);
                if (singleRecord || !@out.IsWritable() || writeOutstanding)
                {
                    break;
                }
            }
        }

        return new EngineResult(Status.OK, EngineResultHandshakeStatus(), consumed, produced);
    }

    private void EngineWriteApplicationData(ByteBuf @in, int length)
    {
        ReadOnlySequence<byte> sequence = @in.AsReadOnlySequence(@in.ReaderIndex(), length);
        bool borrowed = sequence.IsSingleSegment;
        ReadOnlyMemory<byte> data = borrowed ? sequence.First : sequence.ToArray();
        ValueTask operation;

        try
        {
            operation = RunEngine((this, data), static s => OperatingSystem.IsMacOS()
                    ? s.Item1.WritePinnableAsync(s.Item2)
                    : s.Item1.engine.WriteAsync(s.Item2));
        }
        catch (Exception e)
        {
            engineFailure = ToSSLException(e);
            return;
        }

        if (operation.IsCompleted)
        {
            try
            {
                operation.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                engineFailure = ToSSLException(e);
            }

            return;
        }

        // SslStream waits for a renegotiation before it encrypts: the memory of in must stay valid until then.
        writeOperation = operation;
        writeOutstanding = true;

        if (borrowed)
        {
            writeRetained = @in.Retain();
        }

        operation.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(onEngineProgress);
    }

    private async ValueTask WritePinnableAsync(ReadOnlyMemory<byte> data)
    {
        // macOS SslStream pins plaintext. Lease the backing storage until encryption completes.
        using var lease = BufferMemoryLease.ForPinnableMemory(data, out ReadOnlyMemory<byte> storage);
        await engine.WriteAsync(storage).ConfigureAwait(false);
    }

    private bool EngineWritePending()
    {
        if (writeOutstanding && writeOperation.IsCompleted)
        {
            writeOutstanding = false;

            try
            {
                writeOperation.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                engineFailure ??= ToSSLException(e);
            }
            finally
            {
                writeOperation = default;

                if (writeRetained != null)
                {
                    writeRetained.Release();
                    writeRetained = null;
                }
            }
        }

        return writeOutstanding;
    }

    // Starts the outstanding application-data read once the (re)handshake succeeded.
    private void EngineEnsureReading()
    {
        if (openSslEngine != null)
        {
            return;
        }

        if (readOutstanding || !pendingPlaintext.IsEmpty || engineInboundDone || engineClosed ||
                !EngineHandshakeSucceeded())
        {
            return;
        }

        if (!initialHandshakeDone)
        {
            initialHandshakeDone = true;
            SslApplicationProtocol protocol = engine.NegotiatedApplicationProtocol;
            negotiatedApplicationProtocol = protocol.Protocol.IsEmpty ? null : Encoding.UTF8.GetString(protocol.Protocol.Span);
        }

        EngineStartRead();
    }

    private void EngineStartRead()
    {
        readBuffer ??= new byte[MAX_PLAINTEXT_LENGTH];

        if (!EngineGetUseClientMode())
        {
            readCancellation ??= new CancellationTokenSource();
        }

        try
        {
            readOperation = RunEngine(this, static h => h.engine.ReadAsync(h.readBuffer,
                    h.readCancellation?.Token ?? CancellationToken.None));
        }
        catch (Exception e)
        {
            engineFailure ??= ToSSLException(e);
            return;
        }

        readOutstanding = true;

        if (!readOperation.IsCompleted)
        {
            readOperation.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(onEngineProgress);
        }
    }

    // Appends the bytes of the completed reads to out and starts the next read; a read of 0 is the peer's close_notify.
    private int EngineHarvestReads(ByteBuf @out, bool singleRecord)
    {
        int produced = 0;
        if (!pendingPlaintext.IsEmpty)
        {
            produced = DrainPlaintext(@out);
        }

        while (readOutstanding && readOperation.IsCompleted)
        {
            readOutstanding = false;
            int n;

            try
            {
                n = readOperation.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                engineFailure ??= ToSSLException(e);
                return produced;
            }
            finally
            {
                readOperation = default;
            }

            if (n == 0)
            {
                engineInboundDone = true;
                EngineAcknowledgeCloseNotify();
                return produced;
            }

            if (singleRecord)
            {
                @out.WriteBytes(readBuffer.AsSpan(0, n));
                produced += n;
                EngineStartRead();
            }
            else
            {
                pendingPlaintext = readBuffer.AsMemory(0, n);
                produced += DrainPlaintext(@out);
            }
        }

        return produced;
    }

    private int DrainPlaintext(ByteBuf @out)
    {
        int length = Math.Min(@out.WritableBytes(), pendingPlaintext.Length);
        @out.WriteBytes(pendingPlaintext.Span.Slice(0, length));
        pendingPlaintext = pendingPlaintext.Slice(length);
        if (pendingPlaintext.IsEmpty)
        {
            EngineStartRead();
        }

        return length;
    }

    // The JDK SSLEngine answers a received close_notify by itself below TLS 1.3 (TransportContext.passiveInboundClose:
    // "For TLS 1.2 and prior version, it is required to respond with a close_notify alert of its own", unless its
    // outbound is closed already,
    // https://raw.githubusercontent.com/openjdk/jdk17u/master/src/java.base/share/classes/sun/security/ssl/TransportContext.java;
    // RFC 5246 7.2.1: "The other party MUST respond with a close_notify alert of its own",
    // https://www.rfc-editor.org/rfc/rfc5246.txt), and SslHandler relies on it (unwrap's NEED_WRAP after CLOSED, tested by
    // CloseNotifyTest and ParameterizedSslHandlerTest.testCloseNotify). SslStream does not answer (it writes 0 bytes,
    // measured), so the engine closes its outbound side here, which writes the close_notify that the following wrap
    // drains. TLS 1.3 only closes the inbound side, as the JDK engine does.
    private void EngineAcknowledgeCloseNotify()
    {
        if (EngineIsOutboundDone() || engine.SslProtocol == AuthSslProtocols.Tls13)
        {
            return;
        }

        EngineCloseOutbound();
    }

    // Ends the outstanding read before a renegotiation (cancelling its pending read of the mediation stream).
    private void EngineCancelRead()
    {
        if (!readOutstanding || readOperation.IsCompleted || readCancellation == null)
        {
            return;
        }

        CancellationTokenSource cancellation = readCancellation;
        readCancellation = null;
        RunEngine(cancellation, static c =>
        {
            c.Cancel();
            return true;
        });

        if (readOperation.IsCompleted)
        {
            readOutstanding = false;

            try
            {
                readOperation.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                // The read ended without data.
            }
            catch (Exception e)
            {
                engineFailure ??= ToSSLException(e);
            }
            finally
            {
                readOperation = default;
            }
        }

        cancellation.Dispose();
    }

    private Exception EngineCheckFailure()
    {
        if (engineFailureReported || engineDisposed)
        {
            return null;
        }
        if (engineFailure != null)
        {
            return engineFailure;
        }

        if (handshakeOperation != null && (handshakeOperation.IsFaulted || handshakeOperation.IsCanceled))
        {
            // Any exception of the handshake (an AuthenticationException, or what a validation or selection callback
            // threw, which SslStream passes on unchanged) becomes the SSLHandshakeException.
            engineFailure = handshakeOperation.IsFaulted ? ToSSLException(handshakeOperation.Exception.InnerException) :
                    new AuthenticationException("SslStream authentication was cancelled");
            return engineFailure;
        }

        return null;
    }

    private void EngineThrowIfFailed()
    {
        Exception failure = EngineCheckFailure();
        if (failure != null)
        {
            // Report a queued handshake alert through wrap before propagating the failure.
            if (handshakeOperation?.IsFaulted == true && mediation.HasOutput())
            {
                return;
            }

            engineFailureReported = true;
            engineClosed = true;
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    // As SSLHandshakeException.initCause(e) / SSLException(cause): a non-SSL exception becomes the inner exception.
    private static Exception ToSSLException(Exception e)
    {
        return e is AuthenticationException ? e : new AuthenticationException(e.Message, e);
    }

    // ReferenceCountUtil.release(engine): SslStream.Dispose() also disposes the mediation stream, which ends the pending
    // read of SslStream.
    internal void EngineDispose()
    {
        if (engineDisposed)
        {
            return;
        }

        engineDisposed = true;
        engineClosed = true;
        if (openSslEngine != null)
        {
            openSslEngine.Release();
            return;
        }

        try
        {
            RunEngine(this, static h =>
            {
                h.engine.Dispose();
                return true;
            });
        }
        catch (Exception e)
        {
            logger.Debug("SslStream.Dispose() raised an exception.", e);
        }

        EngineObserveCompleted();
        readCancellation?.Dispose();
        readCancellation = null;
    }

    // Consumes the results of completed operations after disposal, so that no failure stays unobserved.
    private void EngineObserveCompleted()
    {
        if (readOutstanding && readOperation.IsCompleted)
        {
            readOutstanding = false;

            try
            {
                readOperation.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // The disposed SslStream ends its read with an exception.
            }

            readOperation = default;
        }

        EngineWritePending();
    }

    // Called by the mediation stream and the SslStream operations whenever SslStream makes progress. Inside an engine
    // call the caller inspects the state itself; otherwise SslStream went on asynchronously, and the waiting
    // SslTasksRunner (NEED_TASK) or a new resume picks up the progress on the event loop.
    private void OnEngineProgress()
    {
        if (engineThread == Environment.CurrentManagedThreadId)
        {
            return;
        }

        if (engineDisposed)
        {
            EngineObserveCompleted();
            return;
        }

        SslTasksRunner runner = Interlocked.Exchange(ref waitingTaskRunner, null);
        if (runner == null)
        {
            if (ctx == null || handshakeOperation == null || Interlocked.Exchange(ref resumeScheduled, 1) != 0)
            {
                return;
            }

            runner = sslTaskRunnerForUnwrap;
        }

        runner.Run();
    }

    // The stream that SslStream reads and writes: one whole TLS record per Push, completing a pending read inline
    // (ManualResetValueTaskSourceCore without RunContinuationsAsynchronously invokes the continuation directly when no
    // context was captured,
    // https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Sources/ManualResetValueTaskSourceCore.cs;
    // "Continuations may run asynchronously if this is false, but they'll never run synchronously if this is true",
    // https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.sources.manualresetvaluetasksourcecore-1.runcontinuationsasynchronously?view=net-10.0),
    // and collecting the records SslStream writes until DrainOutput. A zero-byte read waits for data without consuming
    // it. Inside Netty.NET.Handler.* the simple name Stream is the Netty.NET.Handler.Stream namespace, hence
    // System.IO.Stream.
    private sealed class MediationStream : IOStream, IValueTaskSource<int>
    {
        private const int INITIAL_OUTPUT_CAPACITY = 4096;
        private const int RETAINED_OUTPUT_CAPACITY = 64 * 1024;

        private readonly SslHandler handler;
        private readonly object gate = new object();
        private bool readingClientHello;
        private ByteBuf clientHello;
        private byte[] input = Array.Empty<byte>();
        private int inputOffset;
        private int inputCount;
        private byte[] output = Array.Empty<byte>();
        private int outputCount;
        private ManualResetValueTaskSourceCore<int> readSource;
        private Memory<byte> pendingReadBuffer;
        private bool readPending;
        private CancellationTokenRegistration readRegistration;
        private bool disposed;

        internal MediationStream(SslHandler handler)
        {
            this.handler = handler;
            readingClientHello = handler.serverOptions != null &&
                (Environment.Version.Major == 10 || OperatingSystem.IsWindows());
        }

        internal bool IsReadPending()
        {
            lock (gate)
            {
                return readPending;
            }
        }

        internal bool HasOutput()
        {
            lock (gate)
            {
                return outputCount > 0;
            }
        }

        internal void Push(ByteBuf buffer, int index, int length)
        {
            if (!readingClientHello)
            {
                PushRecord(buffer, index, length);
                return;
            }

            // .NET 10 can parse a continuation as a new ClientHello. SChannel also
            // rejects split headers. Join only initial plaintext fragments that fit one record.
            const int header = SslUtils.SSL_RECORD_HEADER_LENGTH;
            const int handshakeHeader = 4;
            int payload = length - header;
            if (payload <= 0 || buffer.GetByte(index) != SslUtils.SSL_CONTENT_TYPE_HANDSHAKE ||
                buffer.GetByte(index + 1) != 3 || buffer.GetUnsignedShort(index + 3) != payload ||
                payload > MAX_PLAINTEXT_LENGTH ||
                (clientHello != null && (clientHello.GetUnsignedShort(1) != buffer.GetUnsignedShort(index + 1) ||
                    clientHello.ReadableBytes() - header + payload > MAX_PLAINTEXT_LENGTH)))
            {
                FinishClientHello();
                PushRecord(buffer, index, length);
                return;
            }

            if (clientHello == null)
            {
                if (buffer.GetByte(index + header) != 1 ||
                    (payload >= handshakeHeader && buffer.GetUnsignedMedium(index + header + 1) + handshakeHeader <= payload))
                {
                    readingClientHello = false;
                    PushRecord(buffer, index, length);
                    return;
                }

                clientHello = Unpooled.Buffer(length, header + MAX_PLAINTEXT_LENGTH);
                clientHello.WriteBytes(buffer, index, header);
            }

            clientHello.WriteBytes(buffer, index + header, payload);
            int collected = clientHello.ReadableBytes() - header;
            if (collected >= handshakeHeader)
            {
                int expected = handshakeHeader + clientHello.GetUnsignedMedium(header + 1);
                if (collected >= expected || expected > MAX_PLAINTEXT_LENGTH)
                {
                    FinishClientHello();
                }
            }
        }

        private void FinishClientHello()
        {
            readingClientHello = false;
            ByteBuf record = clientHello;
            clientHello = null;
            if (record != null)
            {
                try
                {
                    record.SetShort(3, record.ReadableBytes() - SslUtils.SSL_RECORD_HEADER_LENGTH);
                    PushRecord(record, 0, record.ReadableBytes());
                }
                finally
                {
                    record.Release();
                }
            }
        }

        private void PushRecord(ByteBuf buffer, int index, int length)
        {
            bool complete = false;
            int n = 0;
            CancellationTokenRegistration registration = default;

            lock (gate)
            {
                if (readPending)
                {
                    n = Math.Min(length, pendingReadBuffer.Length);
                    buffer.GetBytes(index, pendingReadBuffer.Span.Slice(0, n));
                    index += n;
                    length -= n;
                    readPending = false;
                    pendingReadBuffer = default;
                    registration = readRegistration;
                    readRegistration = default;
                    complete = true;
                }

                if (length > 0)
                {
                    if (inputOffset + inputCount + length > input.Length)
                    {
                        byte[] grown = inputCount + length > input.Length ?
                                new byte[Math.Max(input.Length * 2, inputCount + length)] : input;
                        System.Buffer.BlockCopy(input, inputOffset, grown, 0, inputCount);
                        input = grown;
                        inputOffset = 0;
                    }

                    buffer.GetBytes(index, input.AsSpan(inputOffset + inputCount, length));
                    inputCount += length;
                }
            }

            if (complete)
            {
                registration.Unregister();
                readSource.SetResult(n);
            }
        }

        internal int DrainOutput(ByteBuf @out)
        {
            lock (gate)
            {
                int n = outputCount;
                if (n == 0)
                {
                    return 0;
                }

                @out.WriteBytes(output.AsSpan(0, n));
                outputCount = 0;

                if (output.Length > RETAINED_OUTPUT_CAPACITY)
                {
                    output = Array.Empty<byte>();
                }

                return n;
            }
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            short version;

            lock (gate)
            {
                if (disposed)
                {
                    return ValueTask.FromException<int>(new ObjectDisposedException(nameof(MediationStream)));
                }

                if (inputCount > 0)
                {
                    int n = Math.Min(buffer.Length, inputCount);
                    input.AsSpan(inputOffset, n).CopyTo(buffer.Span);
                    inputOffset += n;
                    inputCount -= n;
                    if (inputCount == 0)
                    {
                        inputOffset = 0;
                    }

                    return new ValueTask<int>(n);
                }

                readSource.Reset();
                version = readSource.Version;
                pendingReadBuffer = buffer;
                readPending = true;

                if (cancellationToken.CanBeCanceled)
                {
                    readRegistration = cancellationToken.UnsafeRegister(
                            static (s, token) => ((MediationStream) s).CancelPendingRead(token), this);
                }
            }

            handler.OnEngineProgress();

            return new ValueTask<int>(this, version);
        }

        private void CancelPendingRead(CancellationToken token)
        {
            lock (gate)
            {
                if (!readPending)
                {
                    return;
                }

                readPending = false;
                pendingReadBuffer = default;
                readRegistration = default;
            }

            readSource.SetException(new OperationCanceledException(token));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        // SslHandler drives SslStream through its asynchronous members only, which read with ReadAsync.
        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (gate)
            {
                if (outputCount + buffer.Length > output.Length)
                {
                    byte[] grown = new byte[Math.Max(Math.Max(output.Length * 2, INITIAL_OUTPUT_CAPACITY),
                            outputCount + buffer.Length)];
                    System.Buffer.BlockCopy(output, 0, grown, 0, outputCount);
                    output = grown;
                }

                buffer.CopyTo(output.AsSpan(outputCount));
                outputCount += buffer.Length;
            }

            handler.OnEngineProgress();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Write(buffer.AsSpan(offset, count));
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            bool complete = false;
            CancellationTokenRegistration registration = default;

            lock (gate)
            {
                if (!disposed)
                {
                    disposed = true;
                    clientHello?.Release();
                    clientHello = null;

                    if (readPending)
                    {
                        readPending = false;
                        pendingReadBuffer = default;
                        registration = readRegistration;
                        readRegistration = default;
                        complete = true;
                    }
                }
            }

            if (complete)
            {
                registration.Unregister();
                readSource.SetException(new ObjectDisposedException(nameof(MediationStream)));
            }

            base.Dispose(disposing);
        }

        public int GetResult(short token)
        {
            return readSource.GetResult(token);
        }

        public ValueTaskSourceStatus GetStatus(short token)
        {
            return readSource.GetStatus(token);
        }

        public void OnCompleted(Action<object> continuation, object state, short token,
                                ValueTaskSourceOnCompletedFlags flags)
        {
            readSource.OnCompleted(continuation, state, token, flags);
        }
    }
}
