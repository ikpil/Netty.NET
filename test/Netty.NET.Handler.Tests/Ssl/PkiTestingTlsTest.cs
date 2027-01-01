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
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;

namespace Netty.NET.Handler.Tests.Ssl;

public class PkiTestingTlsTest
{

    public static IEnumerable<object[]> ClassicalAlgorithms()
    {
        List<object[]> args = new List<object[]>();

        foreach (SslProvider provider in Tlsv13Providers())
        {
            List<CertificateBuilder.Algorithm> algs = new List<CertificateBuilder.Algorithm>();
            algs.Add(CertificateBuilder.Algorithm.rsa2048);
            algs.Add(CertificateBuilder.Algorithm.ecp256);

            foreach (CertificateBuilder.Algorithm alg in algs)
            {
                args.Add(new object[] { provider, alg });
            }
        }

        return args;
    }

    internal static List<SslProvider> Tlsv13Providers()
    {
        List<SslProvider> providers = new List<SslProvider>();

        if (SslProvider.IsTlsv13Supported(SslProvider.JDK))
        {
            providers.Add(SslProvider.JDK);
        }

        if (OpenSsl.IsAvailable() && OpenSsl.SupportsKeyManagerFactory() && OpenSsl.IsTlsv13Supported())
        {
            providers.Add(SslProvider.OPENSSL);
        }

        return providers;
    }

    public static IEnumerable<object[]> InteroperabilityParams()
    {
        foreach (bool enableOnClient in new[] { true, false })
        {
            foreach (string[] protocols in new string[][] { ["TLSv1.2"], ["TLSv1.3"], ["TLSv1.3", "TLSv1.2"] })
            {
                yield return [enableOnClient, protocols];
            }
        }
    }

    /**
     * A TLS connection with just classical algorithms.
     */
    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ClassicalAlgorithms))]
    public async Task ConnectWithClassicalAlgorithms(SslProvider provider, CertificateBuilder.Algorithm algorithm)
    {
        X509Bundle cert = new CertificateBuilder()
                .WithAlgorithm(algorithm)
                .SetIsCertificateAuthority(true)
                .Subject("CN=localhost")
                .BuildSelfSigned();

        SslContext serverContext = SslContextBuilder.ForServer(cert.ToKeyManagerFactory())
                .SslProvider(provider)
                .Build();

        SslContext clientContext = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .SslProvider(provider)
                .ServerName("localhost")
                .Protocols("TLSv1.3")
                .Build();

        await TestTlsConnection(serverContext, clientContext);
    }

    [Fact]
    public async Task ConnectWithEd25519()
    {
        Assert.SkipUnless(CertificateBuilder.Algorithm.ed25519.IsSupported(),
                "ed25519 is not supported by the BCL on this platform");
        X509Bundle cert = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.ed25519)
                .SetIsCertificateAuthority(true)
                .Subject("CN=localhost")
                .BuildSelfSigned();

        // We currently don't support Ed25519 or Ed448 with the OPENSSL provider,
        // so to use those algorithms we have to use the JDK provider.
        SslProvider provider = SslProvider.JDK;

        SslContext serverContext = SslContextBuilder.ForServer(cert.ToKeyManagerFactory())
                .SslProvider(provider)
                .Build();

        SslContext clientContext = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .SslProvider(provider)
                .ServerName("localhost")
                .Protocols("TLSv1.3")
                .Build();

        await TestTlsConnection(serverContext, clientContext);
    }

    // peerSupportedSignatureAlgorithmsContainEd25519:
    /**
     * The OPENSSL provider should report Ed25519 in the peer's supported signature algorithms when the client
     * offers it, so key managers can see what the client actually supports.
     * <p>
     * This is currently limited to BoringSSL, because stock OpenSSL has no combined signature-and-hash NID for them.
     */
    // The JDK client offers ed25519 in its signature_algorithms extension by default.

    private static bool IsBoringSSLAvailable()
    {
        return OpenSsl.IsBoringSSL() && OpenSsl.IsTlsv13Supported();
    }

    /**
     * A TLS connection using the X25519MLKEM768 hybrid classical-and-quantum-safe key exchange.
     * This protects the ephemeral TLS session key from harvest-now-decrypt-later attacks.
     * <p>
     * The ephemeral session key is used for the symmetric encryption algorithm.
     * To make that quantum safe, we just need to double the bit-width, from AES-128 to AES-256.
     */
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectWithX25519MLKEM768(bool configureViaParameter)
    {
        Assert.SkipUnless(IsBoringSSLAvailable(), "Requires BoringSSL with TLSv1.3.");
        X509Bundle cert = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.ecp256)
                .SetIsCertificateAuthority(true)
                .Subject("CN=localhost")
                .BuildSelfSigned();

        string[] groups = ["X25519MLKEM768"];
        var serverBuilder = SslContextBuilder.ForServer(cert.ToKeyManagerFactory())
                .SslProvider(SslProvider.OPENSSL)
                .Protocols("TLSv1.3");
        if (!configureViaParameter)
        {
            serverBuilder.Option(OpenSslContextOption.GROUPS, (string[])groups.Clone());
        }

        SslContext serverContext = serverBuilder.Build();
        var clientBuilder = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .SslProvider(SslProvider.OPENSSL)
                .ServerName("localhost")
                .Protocols("TLSv1.3");
        if (!configureViaParameter)
        {
            clientBuilder.Option(OpenSslContextOption.GROUPS, (string[])groups.Clone());
        }

        SslContext clientContext = clientBuilder.Build();
        var session = await TestTlsConnection(serverContext, clientContext,
            configureViaParameter ? (string[])groups.Clone() : null);
        Assert.Equal("X25519MLKEM768", session.GetNamedGroup());
    }

    /**
     * It is possible to enable the X25519MLKEM768 hybrid classical-and-quantum-safe key exchange in an interoperable
     * manner.
     * This way, we can allow the classical algorithms to be used as fallback if the peer doesn't support the hybrid
     * quantum safe key exchange.
     * This allows us to gradually introduce quantum safety into complex systems, without forcing all clients and
     * servers to upgrade at the same time.
     */
    [Theory]
    [MemberData(nameof(InteroperabilityParams))]
    public async Task X25519MLKEM768Interoperability(bool enabledOnClient, string[] protocols)
    {
        Assert.SkipUnless(IsBoringSSLAvailable(), "Requires BoringSSL with TLSv1.3.");
        X509Bundle cert = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.ecp256)
                .SetIsCertificateAuthority(true)
                .Subject("CN=localhost")
                .BuildSelfSigned();

        string[] classicalGroups = ["x25519", "secp256r1", "secp384r1", "secp521r1"];
        string[] interoperableGroups = ["X25519MLKEM768", .. classicalGroups];

        var serverBuilder = SslContextBuilder.ForServer(cert.ToKeyManagerFactory())
                .SslProvider(SslProvider.OPENSSL)
                .Protocols(protocols);
        var clientBuilder = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .SslProvider(SslProvider.OPENSSL)
                .ServerName("localhost")
                .Protocols(protocols);

        if (enabledOnClient)
        {
            clientBuilder.Option(OpenSslContextOption.GROUPS, interoperableGroups);
            serverBuilder.Option(OpenSslContextOption.GROUPS, classicalGroups);
        }
        else
        {
            clientBuilder.Option(OpenSslContextOption.GROUPS, classicalGroups);
            serverBuilder.Option(OpenSslContextOption.GROUPS, interoperableGroups);
        }

        var session = await TestTlsConnection(serverBuilder.Build(), clientBuilder.Build(), null);
        Assert.Contains(session.GetNamedGroup(), Array.ConvertAll(classicalGroups, GroupsConverter.ToOpenSsl));
    }

    private async Task<IOpenSslSession> TestTlsConnection(SslContext serverContext, SslContext clientContext,
        string[] groups = null)
    {
        MultiThreadIoEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());
        LocalAddress serverAddress = new LocalAddress(GetType());

        IChannel serverChannel = null;
        IChannel clientChannel = null;

        try
        {
            serverChannel = await new ServerBootstrap()
                    .Channel<LocalServerChannel>()
                    .ChildHandler(new ServerInitializer(serverContext, groups))
                    .Group(group)
                    .BindAsync(serverAddress, TestContext.Current.CancellationToken);

            TaskCompletionSource<IOpenSslSession> promise =
                    new TaskCompletionSource<IOpenSslSession>(
                            TaskCreationOptions.RunContinuationsAsynchronously);

            clientChannel = await new Bootstrap()
                    .Channel<LocalChannel>()
                    .Group(group)
                    .Handler(new ClientInitializer(clientContext, promise, groups))
                    .ConnectAsync(serverAddress, TestContext.Current.CancellationToken);

            var session = await promise.Task;
            if (session != null && LibSsl.Functions.SSL_get0_group_name != null)
            {
                Assert.Contains(session.GetNamedGroup(), OpenSsl.NamedGroups);
            }

            return session;
        }
        finally
        {
            if (clientChannel != null)
            {
                _ = clientChannel.CloseAsync(TestContext.Current.CancellationToken);
            }

            if (serverChannel != null)
            {
                _ = serverChannel.CloseAsync(TestContext.Current.CancellationToken);
            }

            if (clientChannel != null)
            {
                await clientChannel.CloseFuture();
            }

            if (serverChannel != null)
            {
                await serverChannel.CloseFuture();
            }

            await group.ShutdownGracefullyAsync(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1000));
            // Release contexts created for this test to avoid leak failures with OPENSSL_REFCNT.
            ReferenceCountUtil.Release(clientContext);
            ReferenceCountUtil.Release(serverContext);
        }
    }

    private sealed class ServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SslContext serverContext;
        private readonly string[] groups;

        internal ServerInitializer(SslContext serverContext, string[] groups)
        {
            this.serverContext = serverContext;
            this.groups = groups;
        }

        protected override void InitChannel(IChannel ch)
        {
            SslHandler handler = serverContext.NewHandler(ch.Alloc());
            if (groups != null)
            {
                handler.OpenSslEngine().SetNamedGroups(groups);
            }

            ch.Pipeline().AddLast(handler);
        }
    }

    private sealed class ClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SslContext clientContext;
        private readonly TaskCompletionSource<IOpenSslSession> promise;
        private readonly string[] groups;

        internal ClientInitializer(SslContext clientContext, TaskCompletionSource<IOpenSslSession> promise,
            string[] groups)
        {
            this.clientContext = clientContext;
            this.groups = groups;
            this.promise = promise;
        }

        protected override void InitChannel(IChannel ch)
        {
            SslHandler handler = clientContext.NewHandler(ch.Alloc(), "localhost", 0);
            if (groups != null)
            {
                handler.OpenSslEngine().SetNamedGroups(groups);
            }

            ch.Pipeline()
                    .AddLast(handler)
                    .AddLast(new HandshakeResultHandler(handler, promise));
        }
    }

    private sealed class HandshakeResultHandler : ChannelInboundHandlerAdapter
    {
        private readonly TaskCompletionSource<IOpenSslSession> promise;
        private readonly SslHandler handler;

        internal HandshakeResultHandler(SslHandler handler, TaskCompletionSource<IOpenSslSession> promise)
        {
            this.handler = handler;
            this.promise = promise;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent)
            {
                SslHandshakeCompletionEvent shce = (SslHandshakeCompletionEvent) evt;
                if (shce.IsSuccess())
                {
                    promise.SetResult(handler.OpenSslEngine()?.GetSession());
                }
                else
                {
                    promise.SetException(shce.Cause());
                }

                return;
            }

            base.UserEventTriggered(ctx, evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (!promise.TrySetException(cause))
            {
                ctx.FireExceptionCaught(cause);
            }
        }
    }
}
