/*
 * Copyright 2015 The Netty Project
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
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Tests.Ssl;

public abstract class RenegotiateTest
{
    [Fact(Timeout = 30000)]
    public async Task TestClientInitiatedRenegotiationRejected()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        SelfSignedCertificateBundle cert = CachedSelfSignedCertificate();
        SslContext context = SslContextBuilder.ForServer(cert.Key(), cert.Cert())
                .SslProvider(ServerSslProvider())
                .Protocols(SslProtocols.TLS_v1_2)
                .Build();
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var server = new RejectRenegotiationHandler();
        IChannel channel = null;

        try
        {
            channel = await new ServerBootstrap().Group(group).Channel<NioServerSocketChannel>()
                    .ChildHandler(new ActionChannelInitializer<IChannel>(ch =>
                    {
                        SslHandler handler = context.NewHandler(ch.Alloc());
                        handler.SetHandshakeTimeoutMillis(0);
                        ch.Pipeline().AddLast(new RenegotiationObserver(server));
                        ch.Pipeline().AddLast(handler);
                        ch.Pipeline().AddLast(server);
                    }))
                    .BindAsync(new IPEndPoint(IPAddress.Loopback, 0), cancellation);

            // A local SslStream client fails before sending the second ClientHello.
            var start = new ProcessStartInfo("java")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(ResourcesUtil.GetFile(GetType(), "RenegotiatingClient.java").FullName);
            start.ArgumentList.Add(((IPEndPoint) channel.LocalAddress()).Port.ToString());
            start.ArgumentList.Add(Convert.ToBase64String(cert.Cert().RawData));
            using var client = new Process { StartInfo = start };
            try
            {
                client.Start();
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 2)
            {
                Assert.Skip("A JDK with Java source-file support is required for client renegotiation.");
            }

            try
            {
                Task<string> error = client.StandardError.ReadToEndAsync(cancellation);

                async Task<string> ReadClientEventAsync()
                {
                    string line = await client.StandardOutput.ReadLineAsync(cancellation);
                    if (line == null)
                    {
                        Assert.Fail("JDK client exited before reporting its TLS event. " + await error);
                    }

                    return line;
                }

                // Netty starts the 20-second wait when connect completes, including the initial handshake.
                Assert.Equal("connected", await ReadClientEventAsync());
                string result = await ReadClientEventAsync().WaitAsync(TimeSpan.FromSeconds(20), cancellation);
                Assert.Equal("rejected", result);
                await server.Closed.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellation);
                await client.WaitForExitAsync(cancellation);
                Assert.True(client.ExitCode == 0, await error);
                Assert.Empty(await client.StandardOutput.ReadToEndAsync(cancellation));
                Assert.True(server.ReceivedRenegotiation);
                Assert.Equal(1, server.Handshakes);
            }
            finally
            {
                if (!client.HasExited)
                {
                    client.Kill();
                }
            }
        }
        finally
        {
            if (channel != null)
            {
                await channel.CloseAsync();
            }

            _ = group.ShutdownGracefullyAsync();
            ReferenceCountUtil.Release(context);
        }
    }

    // Verify the second handshake reached the server before SslStream processes it.
    private sealed class RenegotiationObserver(RejectRenegotiationHandler server) : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            if (server.Handshakes == 1 && msg is ByteBuf buffer && buffer.IsReadable() &&
                    buffer.GetByte(buffer.ReaderIndex()) == SslUtils.SSL_CONTENT_TYPE_HANDSHAKE)
            {
                server.ReceivedRenegotiation = true;
            }

            ctx.FireChannelRead(msg);
        }
    }

    private sealed class RejectRenegotiationHandler : ChannelInboundHandlerAdapter
    {
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Handshakes;
        internal bool ReceivedRenegotiation;

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent handshake && handshake.IsSuccess())
            {
                Handshakes++;
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _ = ctx.CloseAsync();
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            Closed.TrySetResult();
        }
    }

    public static bool IsMacOS
    {
        get
        {
            return OperatingSystem.IsMacOS();
        }
    }

    [Fact(Timeout = 30000, SkipWhen = nameof(IsMacOS),
        Skip = "SslStream on macOS cannot initiate server renegotiation.")]
    public Task TestRenegotiateServer()
    {
        return RunServerRenegotiation(VerifyResult, TestContext.Current.CancellationToken);
    }

    protected async Task RunServerRenegotiation(Action<AtomicReference<Exception>> verifyResult,
            CancellationToken cancellationToken)
    {
        var initialError = new AtomicReference<Exception>();
        var error = new AtomicReference<Exception>();
        CountdownEvent latch = new CountdownEvent(2);
        SelfSignedCertificateBundle cert = CachedSelfSignedCertificate();
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(LocalIoHandler.NewFactory());
        SslProvider sslProvider = ServerSslProvider();
        SslContext context = SslContextBuilder.ForServer(cert.Key(), cert.Cert())
                .SslProvider(sslProvider)
                .Protocols(SslProtocols.TLS_v1_2)
                .Build();

        try
        {
            ServerBootstrap sb = new ServerBootstrap();
            sb.Group(group).Channel<LocalServerChannel>()
                    .ChildHandler(new ServerInitializer(context, initialError, error, latch));
            IChannel channel = await sb.BindAsync(new LocalAddress(GetType()), cancellationToken);

            SslContext clientContext = SslContextBuilder.ForClient()
                    .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                    .SslProvider(SslProvider.JDK)
                    .Protocols(SslProtocols.TLS_v1_2)
                    .Build();

            Bootstrap bootstrap = new Bootstrap();
            bootstrap.Group(group).Channel<LocalChannel>()
                    .Handler(new ClientInitializer(clientContext, initialError, latch));

            IChannel clientChannel = await bootstrap.ConnectAsync(channel.LocalAddress(),
                    cancellationToken);
            latch.Wait(cancellationToken);
            await clientChannel.CloseAsync(cancellationToken);
            await channel.CloseAsync(cancellationToken);

            if (initialError.Get() is Exception cause)
            {
                ExceptionDispatchInfo.Throw(cause);
            }

            verifyResult(error);
        }
        finally
        {
            _ = group.ShutdownGracefullyAsync();
            ReferenceCountUtil.Release(context);
        }
    }

    private sealed class ServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SslContext context;
        private readonly AtomicReference<Exception> initialError;
        private readonly AtomicReference<Exception> error;
        private readonly CountdownEvent latch;

        internal ServerInitializer(SslContext context, AtomicReference<Exception> initialError,
                AtomicReference<Exception> error, CountdownEvent latch)
        {
            this.context = context;
            this.initialError = initialError;
            this.error = error;
            this.latch = latch;
        }

        protected override void InitChannel(IChannel ch)
        {
            SslHandler handler = context.NewHandler(ch.Alloc());
            handler.SetHandshakeTimeoutMillis(0);
            ch.Pipeline().AddLast(handler);
            ch.Pipeline().AddLast(new RenegotiatingHandler(initialError, error, latch));
        }
    }

    private sealed class RenegotiatingHandler : ChannelInboundHandlerAdapter
    {
        private readonly AtomicReference<Exception> initialError;
        private readonly AtomicReference<Exception> error;
        private readonly CountdownEvent latch;
        private bool renegotiate;

        internal RenegotiatingHandler(AtomicReference<Exception> initialError, AtomicReference<Exception> error,
                CountdownEvent latch)
        {
            this.initialError = initialError;
            this.error = error;
            this.latch = latch;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
        }

        public override void UserEventTriggered(
                IChannelHandlerContext ctx, object evt)
        {
            if (!renegotiate && evt is SslHandshakeCompletionEvent)
            {
                SslHandshakeCompletionEvent @event = (SslHandshakeCompletionEvent) evt;

                if (@event.IsSuccess())
                {
                    SslHandler handler = ctx.Pipeline().Get<SslHandler>();

                    renegotiate = true;
                    _ = handler.RenegotiateAsync().ContinueWith(future =>
                    {
                        if (!future.IsCompletedSuccessfully)
                        {
                            error.CompareAndSet(null, CauseOf(future));
                            _ = ctx.CloseAsync();
                        }

                        CountDown(latch);
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                else
                {
                    initialError.CompareAndSet(null, @event.Cause());
                    CountDown(latch);

                    _ = ctx.CloseAsync();
                }
            }
        }
    }

    private sealed class ClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SslContext clientContext;
        private readonly AtomicReference<Exception> error;
        private readonly CountdownEvent latch;

        internal ClientInitializer(SslContext clientContext, AtomicReference<Exception> error, CountdownEvent latch)
        {
            this.clientContext = clientContext;
            this.error = error;
            this.latch = latch;
        }

        protected override void InitChannel(IChannel ch)
        {
            SslHandler handler = clientContext.NewHandler(ch.Alloc());
            handler.SetHandshakeTimeoutMillis(0);
            ch.Pipeline().AddLast(handler);
            ch.Pipeline().AddLast(new ClientHandshakeHandler(error, latch));
        }
    }

    private sealed class ClientHandshakeHandler : ChannelInboundHandlerAdapter
    {
        private readonly AtomicReference<Exception> error;
        private readonly CountdownEvent latch;

        internal ClientHandshakeHandler(AtomicReference<Exception> error, CountdownEvent latch)
        {
            this.error = error;
            this.latch = latch;
        }

        public override void UserEventTriggered(
                IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent)
            {
                SslHandshakeCompletionEvent @event = (SslHandshakeCompletionEvent) evt;
                if (!@event.IsSuccess())
                {
                    error.CompareAndSet(null, @event.Cause());
                    _ = ctx.CloseAsync();
                }

                CountDown(latch);
            }
        }
    }

    protected abstract SslProvider ServerSslProvider();

    // CLR: throw cause rethrows the Throwable with its own stack trace; ExceptionDispatchInfo.Throw does the same for an
    // Exception (https://learn.microsoft.com/dotnet/api/system.runtime.exceptionservices.exceptiondispatchinfo.throw), as
    // SslHandler rethrows.
    protected virtual void VerifyResult(AtomicReference<Exception> error)
    {
        Exception cause = error.Get();
        if (cause != null)
        {
            ExceptionDispatchInfo.Throw(cause);
        }
    }

    // ---- CLR-only helpers -----------------------------------------------------------------------------------------

    private static Exception CauseOf(Task future)
    {
        if (future.IsFaulted)
        {
            return future.Exception.InnerException;
        }

        return future.IsCanceled ? new TaskCanceledException(future) : null;
    }

    private static void CountDown(CountdownEvent latch)
    {
        lock (latch)
        {
            if (latch.CurrentCount > 0)
            {
                latch.Signal();
            }
        }
    }

    // CLR: CachedSelfSignedCertificate.getCachedCertificate() returns a cached SelfSignedCertificate; both are
    // @Deprecated test units that are not ported ("@deprecated Use the {@code CertificateBuilder} from {@code
    // netty-pkitesting} instead", recorded by the lead, docs/handler-ssl-design.md), so the nested
    // SelfSignedCertificateBundle caches the X509Bundle that SelfSignedCertificate's
    // CertificateBuilderCertGenerator builds by default: a self-signed certificate authority "CN=localhost" with
    // an RSA 2048 key. Its Cert() is the certificate and Key() the key, which is the BCL key object of the
    // bundle's key pair.
    private static readonly Lazy<SelfSignedCertificateBundle> CACHED_CERTIFICATE =
            new Lazy<SelfSignedCertificateBundle>(() => new SelfSignedCertificateBundle(new CertificateBuilder()
                    .SetIsCertificateAuthority(true)
                    .Subject("CN=localhost")
                    .Rsa2048()
                    .BuildSelfSigned()));

    private static SelfSignedCertificateBundle CachedSelfSignedCertificate()
    {
        return CACHED_CERTIFICATE.Value;
    }

    private sealed class SelfSignedCertificateBundle
    {
        private readonly X509Bundle bundle;

        internal SelfSignedCertificateBundle(X509Bundle bundle)
        {
            this.bundle = bundle;
        }

        internal X509Certificate2 Cert()
        {
            return bundle.GetCertificate();
        }

        internal AsymmetricAlgorithm Key()
        {
            return (AsymmetricAlgorithm) bundle.GetKeyPair();
        }
    }
}
