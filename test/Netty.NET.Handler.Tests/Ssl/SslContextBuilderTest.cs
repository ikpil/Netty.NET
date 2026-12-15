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
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Channels.Embedded;
using AuthSslProtocols = System.Security.Authentication.SslProtocols;
using NettySslProtocols = Netty.NET.Handler.Ssl.SslProtocols;

namespace Netty.NET.Handler.Tests.Ssl;

//
// Not ported (recorded as CLR-inapplicable in docs/handler-porting-manifest.json): the tests that need OpenSSL
// (netty-tcnative), which is library-not-ported (owner decision 2026-11-24) so that SslProvider.OPENSSL cannot be built
// (src/Netty.NET.Handler/Ssl/SslContext.cs): testClientContextFromFileOpenssl, testClientContextOpenssl,
// testCombinedPemFileClientContextOpenssl, testKeyStoreTypeOpenssl, testServerContextFromFileOpenssl,
// testServerContextOpenssl, testContextFromManagersOpenssl, testInvalidCipherOpenSSL, testUnsupportedPrivateKeyFailsFastForServer
// and testUnsupportedPrivateKeyFailsFastForClient (with their helper testUnsupportedPrivateKeyFailsFast, which assume a
// BoringSSL or AWS-LC OpenSsl), and openSslCredentialApiIsNotAvailableWithJdkProvider, whose OpenSslCredential and
// SslContextBuilder.addCredential are library-not-ported. The original comments of testInvalidCipherOpenSSL:
// This may fail or not depending on the OpenSSL version used
// See https://github.com/openssl/openssl/issues/7196
// ok
public class SslContextBuilderTest
{

    [Fact]
    public void TestClientContextFromFileJdk()
    {
        TestClientContextFromFile(SslProvider.JDK);
    }

    [Fact]
    public void TestClientContextJdk()
    {
        TestClientContext(SslProvider.JDK);
    }

    [Fact]
    public void TestCombinedPemFileClientContextJdk()
    {
        TestServerContextWithCombinedCertAndKeyInPem(SslProvider.JDK);
    }

    [Fact]
    public void TestKeyStoreTypeJdk()
    {
        TestKeyStoreType(SslProvider.JDK);
    }

    [Fact]
    public void TestServerContextFromFileJdk()
    {
        TestServerContextFromFile(SslProvider.JDK);
    }

    [Fact]
    public void TestServerContextJdk()
    {
        TestServerContext(SslProvider.JDK);
    }

    [Fact]
    public void TestEnabledProtocolsAreNotSharedBetweenEngines()
    {
        FileInfo certificate = ResourcesUtil.GetFile(GetType(), "test.crt");
        FileInfo key = ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem");
        SslContext context = SslContextBuilder.ForServer(certificate, key)
            .SslProvider(SslProvider.JDK)
            .Protocols(NettySslProtocols.TLS_v1_3, NettySslProtocols.TLS_v1_2, NettySslProtocols.TLS_v1_3)
            .Build();

        try
        {
            SslHandler first = context.NewHandler(UnpooledByteBufAllocator.Default);
            using SslStream firstStream = first.Engine();
            SslHandler second = context.NewHandler(UnpooledByteBufAllocator.Default);
            using SslStream secondStream = second.Engine();
            SslServerAuthenticationOptions firstOptions = ServerOptions(first);
            SslServerAuthenticationOptions secondOptions = ServerOptions(second);
            const AuthSslProtocols contextProtocols = AuthSslProtocols.Tls13 | AuthSslProtocols.Tls12;

            Assert.Equal(contextProtocols, firstOptions.EnabledSslProtocols);
            Assert.Equal(contextProtocols, secondOptions.EnabledSslProtocols);

            AuthSslProtocols protocols = firstOptions.EnabledSslProtocols;
            protocols &= ~AuthSslProtocols.Tls13;
            Assert.Equal(AuthSslProtocols.Tls12, protocols);
            Assert.Equal(contextProtocols, firstOptions.EnabledSslProtocols);
            Assert.Equal(contextProtocols, secondOptions.EnabledSslProtocols);

            firstOptions.EnabledSslProtocols = AuthSslProtocols.Tls12;
            Assert.Equal(AuthSslProtocols.Tls12, firstOptions.EnabledSslProtocols);
            Assert.Equal(contextProtocols, secondOptions.EnabledSslProtocols);

            SslHandler third = context.NewHandler(UnpooledByteBufAllocator.Default);
            using SslStream thirdStream = third.Engine();
            Assert.Equal(contextProtocols, ServerOptions(third).EnabledSslProtocols);
        }
        finally
        {
            ReferenceCountUtil.Release(context);
        }
    }

    [Fact]
    public void TestContextFromManagersJdk()
    {
        TestContextFromManagers(SslProvider.JDK);
    }

    [Fact]
    public void SslContextBuilderAcceptsNullMaterial()
    {
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .KeyManager((AsymmetricAlgorithm) null, (X509Certificate2[]) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .KeyManager((AsymmetricAlgorithm) null, null, (X509Certificate2[]) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .KeyManager((SslStreamCertificateContext) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .KeyManager((LocalCertificateSelectionCallback) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .TrustManager((X509Certificate2[]) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .TrustManager((X509ChainPolicy) null)));
        Assert.Null(Record.Exception(() => SslContextBuilder.ForClient()
                .TrustManager((RemoteCertificateValidationCallback) null)));
    }

    [Fact]
    public void SslContextBuilderResetToNullClearsTrustMaterial()
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        X509Certificate2 certificate = cert.GetCertificate();
        SslContext serverContext = SslContextBuilder.ForServer(Key(cert), certificate).Build();

        SslContextBuilder callback = SslContextBuilder.ForClient().TrustManager((_, peer, _, _) =>
                peer != null && peer.GetRawCertData().AsSpan().SequenceEqual(certificate.RawData));
        SslContextBuilder certificates = SslContextBuilder.ForClient().TrustManager(certificate);

        CompleteHandshake(NewClientHandler(callback), NewServerHandler(serverContext));
        CompleteHandshake(NewClientHandler(certificates), NewServerHandler(serverContext));

        AssertServerCertificateRejected(SslContextBuilder.ForClient(), serverContext);
        AssertServerCertificateRejected(callback.TrustManager((RemoteCertificateValidationCallback) null), serverContext);
        AssertServerCertificateRejected(certificates.TrustManager((X509ChainPolicy) null), serverContext);
        AssertServerCertificateRejected(SslContextBuilder.ForClient().TrustManager(certificate)
                .TrustManager((X509Certificate2[]) null), serverContext);
    }

    [Fact]
    public void SslContextBuilderResetToNullClearsKeyMaterial()
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        X509Certificate2 certificate = cert.GetCertificate();
        SslStreamCertificateContext clientIdentity = cert.ToKeyManagerFactory();
        SslContext serverContext = SslContextBuilder.ForServer(Key(cert), certificate)
                .TrustManager(certificate)
                .ClientAuth(ClientAuth.OPTIONAL)
                .Build();

        LocalCertificateSelectionCallback selectCertificate = (_, _, _, _, _) => clientIdentity.TargetCertificate;
        SslContextBuilder callback = SslContextBuilder.ForClient()
                .TrustManager(certificate)
                .KeyManager(selectCertificate);
        SslContextBuilder key = SslContextBuilder.ForClient()
                .TrustManager(certificate)
                .KeyManager(Key(cert), certificate);

        AssertClientCertificate(callback, serverContext, certificate);
        AssertClientCertificate(key, serverContext, certificate);

        AssertClientCertificate(SslContextBuilder.ForClient().TrustManager(certificate), serverContext, null);
        AssertClientCertificate(callback.KeyManager((LocalCertificateSelectionCallback) null), serverContext, null);
        AssertClientCertificate(key.KeyManager((SslStreamCertificateContext) null), serverContext, null);
        AssertClientCertificate(SslContextBuilder.ForClient().TrustManager(certificate).KeyManager(Key(cert), certificate)
                .KeyManager((AsymmetricAlgorithm) null, (X509Certificate2[]) null), serverContext, null);
    }

    [Fact]
    public void TestChooseClientAliasReturnsNull()
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        X509Certificate2 certificate = cert.GetCertificate();
        SslContext serverContext = SslContextBuilder.ForServer(Key(cert), certificate)
                .ClientAuth(ClientAuth.OPTIONAL)
                .Build();

        // SslStream selects the certificate directly, without a separate alias lookup.
        bool requested = false;
        LocalCertificateSelectionCallback chooseClientAlias = (_, _, _, remoteCertificate, _) =>
        {
            // Ignore preselection before the server has requested a client certificate.
            requested |= remoteCertificate != null;
            return null;
        };

        SslContextBuilder client = SslContextBuilder.ForClient()
                .TrustManager(certificate)
                .KeyManager(chooseClientAlias);

        AssertClientCertificate(client, serverContext, null);
        Assert.True(requested);
    }

    [Fact]
    public void SslContextBuilderCopiesKeyCertChain()
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        X509Certificate2 original = cert.GetCertificate();
        X509Bundle replacement = new CertificateBuilder()
                .Subject("CN=replacement")
                .Rsa2048()
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();
        using X509Certificate2 replacementCertificate = replacement.GetCertificate();
        using AsymmetricAlgorithm replacementKey = Key(replacement);

        X509Certificate2[] chain = { original };
        SslContextBuilder builder = SslContextBuilder.ForServer(Key(cert), chain);
        chain[0] = replacementCertificate;

        SslHandler clientHandler = NewClientHandler(SslContextBuilder.ForClient().TrustManager(original));
        CompleteHandshake(clientHandler, NewServerHandler(builder.Build()), () =>
        {
            Assert.Equal(original.RawData, clientHandler.Engine().RemoteCertificate?.GetRawCertData());
        });
    }

    private static void AssertServerCertificateRejected(SslContextBuilder builder, SslContext serverContext)
    {
        SslHandler clientHandler = NewClientHandler(builder);
        SslHandler serverHandler = NewServerHandler(serverContext);
        Exception failure = Record.Exception(() => CompleteHandshake(clientHandler, serverHandler));

        Assert.NotNull(failure);
        Assert.IsAssignableFrom<AuthenticationException>(clientHandler.HandshakeTask().Exception?.InnerException);
    }

    private static void AssertClientCertificate(SslContextBuilder builder, SslContext serverContext,
            X509Certificate2 expectedCertificate)
    {
        SslHandler serverHandler = NewServerHandler(serverContext);
        CompleteHandshake(NewClientHandler(builder), serverHandler, () =>
        {
            Assert.Equal(expectedCertificate?.RawData, serverHandler.Engine().RemoteCertificate?.GetRawCertData());
        });
    }

    private static SslHandler NewClientHandler(SslContextBuilder builder)
    {
        return builder.Build().NewHandler(UnpooledByteBufAllocator.Default, "localhost", 443);
    }

    private static SslHandler NewServerHandler(SslContext context)
    {
        SslHandler handler = context.NewHandler(UnpooledByteBufAllocator.Default);
        // This test must authenticate certificates on each handshake.
        handler.ServerOptions().AllowTlsResume = false;
        return handler;
    }

    private static void CompleteHandshake(SslHandler clientHandler, SslHandler serverHandler, Action verify = null)
    {
        EmbeddedChannel server = new EmbeddedChannel(serverHandler);
        EmbeddedChannel client = new EmbeddedChannel(clientHandler);

        try
        {
            while (ParameterizedSslHandlerTest.ForwardTlsRecords(client, server) |
                    ParameterizedSslHandlerTest.ForwardTlsRecords(server, client))
            {
                // Drain the handshake records on both peers.
            }

            Assert.True(clientHandler.HandshakeTask().IsCompletedSuccessfully);
            Assert.True(serverHandler.HandshakeTask().IsCompletedSuccessfully);
            verify?.Invoke();
        }
        finally
        {
            try
            {
                client.FinishAndReleaseAll();
            }
            finally
            {
                server.FinishAndReleaseAll();
            }
        }
    }

    private void TestServerContextWithCombinedCertAndKeyInPem(SslProvider provider)
    {
        string pem = "-----BEGIN CERTIFICATE-----\n" +
                     "MIIB1jCCAX0CCQDq4PSOirh7MDAJBgcqhkjOPQQBMHIxCzAJBgNVBAYTAlVTMQsw\n" +
                     "CQYDVQQIDAJDQTEMMAoGA1UEBwwDRm9vMQwwCgYDVQQKDANCYXIxDDAKBgNVBAsM\n" +
                     "A0JhejEQMA4GA1UEAwwHQmFyLmNvbTEaMBgGCSqGSIb3DQEJARYLZm9vQGJhci5j\n" +
                     "b20wHhcNMjIxMDAyMTYzODAyWhcNMjIxMjAxMTYzODAyWjB2MQswCQYDVQQGEwJV\n" +
                     "UzELMAkGA1UECAwCQ0ExDDAKBgNVBAcMA0ZvbzEMMAoGA1UECgwDQmFyMQwwCgYD\n" +
                     "VQQLDANiYXoxFDASBgNVBAMMC2Jhci5iYXIuYmF6MRowGAYJKoZIhvcNAQkBFgtm\n" +
                     "b29AYmFyLmNvbTBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IABHiEmjPEqQbqXYMB\n" +
                     "nAPOv24rJf6MhTwHB0QC1suZ9q9XFUkalnqGryqf/emHs81RsXWKz4sCsbIJkmHz\n" +
                     "H8HYhmkwCQYHKoZIzj0EAQNIADBFAiBCgzxZ5qviemPdejt2WazSgwNJTbirzoQa\n" +
                     "FMv2XFTTCwIhANS3fZ8BulbYkdRWVEFwm2FGotqLfC60JA/gg/brlWSP\n" +
                     "-----END CERTIFICATE-----\n" +
                     "-----BEGIN EC PRIVATE KEY-----\n" +
                     "MHcCAQEEIF8RlaD0JX8u2Lryq1+AbYfDaTBPJnPSA8+N2L12YuuUoAoGCCqGSM49\n" +
                     "AwEHoUQDQgAEeISaM8SpBupdgwGcA86/bisl/oyFPAcHRALWy5n2r1cVSRqWeoav\n" +
                     "Kp/96YezzVGxdYrPiwKxsgmSYfMfwdiGaQ==\n" +
                     "-----END EC PRIVATE KEY-----";

        MemoryStream certStream = new MemoryStream(Encoding.ASCII.GetBytes(pem));
        MemoryStream keyStream = new MemoryStream(Encoding.ASCII.GetBytes(pem));

        SslContext context = SslContextBuilder.ForServer(certStream, keyStream, null)
                                              .SslProvider(provider)
                                              .ClientAuth(ClientAuth.OPTIONAL)
                                              .Build();

        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.True(GetWantClientAuth(engine));
        Assert.False(GetNeedClientAuth(engine));
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    // CLR: OpenSsl.ensureAvailability() has no counterpart (OpenSsl is library-not-ported, owner decision 2026-11-24); it
    // only guards the OpenSSL environment of the CI and the asserted behaviour is the JDK provider's. setEnabledCipherSuites
    // fails an unknown name with IllegalArgumentException; JdkSslContext reports "Unsupported CipherSuite:
    // SOME_INVALID_CIPHER" as ArgumentException when newHandler configures the cipher suites, before it would refuse to
    // create a CipherSuitesPolicy on Windows (src/Netty.NET.Handler/Ssl/JdkSslContext.cs ToTlsCipherSuites).
    [Fact]
    public void TestInvalidCipherJdk()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            TestInvalidCipher(SslProvider.JDK);
        });
    }

    [Fact]
    public void TestServerContextWithSecureRandom()
    {
        TestServerContextWithSecureRandom0(SslProvider.JDK, new SpySecureRandom());
    }

    [Fact]
    public void TestClientContextWithSecureRandom()
    {
        TestClientContextWithSecureRandom0(SslProvider.JDK, new SpySecureRandom());
    }

    private static void TestKeyStoreType(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForServer(cert.ToTempCertChainPem(), cert.ToTempPrivateKeyPem())
                .SslProvider(provider)
                .KeyStoreType("PKCS12");
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestInvalidCipher(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForClient()
                .SslProvider(provider)
                .Ciphers(new[] { "SOME_INVALID_CIPHER" })
                .KeyManager(cert.ToTempCertChainPem(),
                        cert.ToTempPrivateKeyPem())
                .TrustManager(cert.ToTempCertChainPem());
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestClientContextFromFile(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForClient()
                                                     .SslProvider(provider)
                                                     .KeyManager(cert.ToTempCertChainPem(),
                                                             cert.ToTempPrivateKeyPem())
                                                     .TrustManager(cert.ToTempCertChainPem())
                                                     .ClientAuth(ClientAuth.OPTIONAL);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(engine));
        Assert.False(GetNeedClientAuth(engine));
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestClientContext(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForClient()
                                                     .SslProvider(provider)
                                                     .KeyManager(Key(cert), cert.GetCertificate())
                                                     .TrustManager(cert.GetCertificate())
                                                     .ClientAuth(ClientAuth.OPTIONAL);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(engine));
        Assert.False(GetNeedClientAuth(engine));
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestServerContextFromFile(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForServer(cert.ToTempCertChainPem(), cert.ToTempPrivateKeyPem())
                                                     .SslProvider(provider)
                                                     .TrustManager(cert.ToTempCertChainPem())
                                                     .ClientAuth(ClientAuth.OPTIONAL);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.True(GetWantClientAuth(engine));
        Assert.False(GetNeedClientAuth(engine));
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestServerContext(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForServer(Key(cert), cert.GetCertificate())
                                                     .SslProvider(provider)
                                                     .TrustManager(cert.GetCertificate())
                                                     .ClientAuth(ClientAuth.REQUIRE);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(engine));
        Assert.True(GetNeedClientAuth(engine));
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestServerContextWithSecureRandom0(SslProvider provider,
                                                          SpySecureRandom secureRandom)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForServer(Key(cert), cert.GetCertificate())
                .SslProvider(provider)
                .SecureRandom(secureRandom)
                .TrustManager(cert.GetCertificate())
                .ClientAuth(ClientAuth.REQUIRE);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(engine));
        Assert.True(GetNeedClientAuth(engine));
        Assert.Equal(0, secureRandom.GetCount());
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    private static void TestClientContextWithSecureRandom0(SslProvider provider,
                                                          SpySecureRandom secureRandom)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        SslContextBuilder builder = SslContextBuilder.ForClient()
                .SslProvider(provider)
                .SecureRandom(secureRandom)
                .KeyManager(Key(cert), cert.GetCertificate())
                .TrustManager(cert.GetCertificate())
                .ClientAuth(ClientAuth.OPTIONAL);
        SslContext context = builder.Build();
        SslHandler engine = context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(engine));
        Assert.False(GetNeedClientAuth(engine));
        Assert.Equal(0, secureRandom.GetCount());
        engine.Engine().Dispose();
        ReferenceCountUtil.Release(context);
    }

    // CLR: the anonymous X509ExtendedKeyManager serves the client and the server builder; a KeyManager is the
    // LocalCertificateSelectionCallback of a client and the ServerCertificateSelectionCallback of a server (two BCL
    // delegates, see SslContextBuilder.KeyManager(ServerCertificateSelectionCallback)), so its two alias choices are the
    // nested CustomKeyManager's ChooseClientCertificate (chooseClientAlias "cert_sent_to_server", whose
    // getCertificateChain returns an empty chain, so no certificate is sent) and ChooseServerCertificate (chooseServerAlias
    // null: no certificate). The anonymous X509ExtendedTrustManager accepts every certificate: the callback returns true.
    private static void TestContextFromManagers(SslProvider provider)
    {
        X509Bundle cert = CachedSelfSignedCertificate();
        CustomKeyManager customKeyManager = new CustomKeyManager(cert);
        RemoteCertificateValidationCallback customTrustManager = (sender, certificate, chain, errors) => true;
        SslContextBuilder client_builder = SslContextBuilder.ForClient()
                                                     .SslProvider(provider)
                                                     .KeyManager(
                                                             (LocalCertificateSelectionCallback)
                                                             customKeyManager.ChooseClientCertificate)
                                                     .TrustManager(customTrustManager)
                                                     .ClientAuth(ClientAuth.OPTIONAL);
        SslContext client_context = client_builder.Build();
        SslHandler client_engine = client_context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(client_engine));
        Assert.False(GetNeedClientAuth(client_engine));
        client_engine.Engine().Dispose();
        SslContextBuilder server_builder = SslContextBuilder.ForServer(
                                                             (ServerCertificateSelectionCallback)
                                                             customKeyManager.ChooseServerCertificate)
                                                     .SslProvider(provider)
                                                     .TrustManager(customTrustManager)
                                                     .ClientAuth(ClientAuth.REQUIRE);
        SslContext server_context = server_builder.Build();
        SslHandler server_engine = server_context.NewHandler(UnpooledByteBufAllocator.Default);
        Assert.False(GetWantClientAuth(server_engine));
        Assert.True(GetNeedClientAuth(server_engine));
        server_engine.Engine().Dispose();
        ReferenceCountUtil.Release(client_context);
        ReferenceCountUtil.Release(server_context);
    }

    private sealed class CustomKeyManager
    {
        private readonly X509Bundle cert;

        internal CustomKeyManager(X509Bundle cert)
        {
            this.cert = cert;
        }

        internal X509Certificate ChooseClientCertificate(object sender, string targetHost,
                X509CertificateCollection localCertificates, X509Certificate remoteCertificate,
                string[] acceptableIssuers)
        {
            X509Certificate2[] certificates = GetCertificateChain("cert_sent_to_server");
            return certificates.Length == 0 ? null : certificates[0];
        }

        internal X509Certificate ChooseServerCertificate(object sender, string hostName)
        {
            return null;
        }

        private X509Certificate2[] GetCertificateChain(string s)
        {
            X509Certificate2[] certificates = new X509Certificate2[1];
            certificates[0] = cert.GetCertificate();
            return new X509Certificate2[0];
        }
    }

    // CLR: SecureRandom's next* methods are drawn from RandomNumberGenerator's byte producers, which SpySecureRandom
    // counts: GetBytes(byte[]) is abstract, GetBytes(byte[], int, int), GetBytes(Span<byte>) and the GetNonZeroBytes
    // overloads are virtual ("When overridden in a derived class, fills an array of bytes with a cryptographically strong
    // random sequence of values", https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.randomnumbergenerator?view=net-10.0);
    // each fills from the static RandomNumberGenerator.Fill (or the default generator of Create() for non-zero bytes), as
// super.nextInt() draws from the default SecureRandom. The
    // counter is updated with Interlocked, as a context may draw from several threads.
    private sealed class SpySecureRandom : RandomNumberGenerator
    {
        private int count;

        public override void GetBytes(byte[] data)
        {
            Interlocked.Increment(ref count);
            Fill(data);
        }

        public override void GetBytes(byte[] data, int offset, int count)
        {
            Interlocked.Increment(ref this.count);
            Fill(data.AsSpan(offset, count));
        }

        public override void GetBytes(Span<byte> data)
        {
            Interlocked.Increment(ref count);
            Fill(data);
        }

        public override void GetNonZeroBytes(byte[] data)
        {
            Interlocked.Increment(ref count);
            FillNonZero(data);
        }

        public override void GetNonZeroBytes(Span<byte> data)
        {
            Interlocked.Increment(ref count);
            FillNonZero(data);
        }

        private static void FillNonZero(Span<byte> data)
        {
            using (RandomNumberGenerator random = Create())
            {
                random.GetNonZeroBytes(data);
            }
        }

        public int GetCount()
        {
            return Volatile.Read(ref count);
        }
    }

    private static readonly Lazy<X509Bundle> CACHED_CERTIFICATE = new Lazy<X509Bundle>(
            () => new CertificateBuilder()
                    .Subject("CN=localhost")
                    .Rsa2048()
                    .SetIsCertificateAuthority(true)
                    .BuildSelfSigned());

    private static X509Bundle CachedSelfSignedCertificate()
    {
        return CACHED_CERTIFICATE.Value;
    }

    private static AsymmetricAlgorithm Key(X509Bundle cert)
    {
        return (AsymmetricAlgorithm) cert.GetKeyPair();
    }

    // ClientCertificateRequired requests a certificate in both modes. The validation callback decides whether a
    // missing certificate is allowed.
    private static bool GetWantClientAuth(SslHandler engine)
    {
        SslServerAuthenticationOptions options = ServerOptions(engine);
        return options != null && options.ClientCertificateRequired && AcceptsMissingClientCertificate(options);
    }

    private static bool GetNeedClientAuth(SslHandler engine)
    {
        SslServerAuthenticationOptions options = ServerOptions(engine);
        return options != null && options.ClientCertificateRequired && !AcceptsMissingClientCertificate(options);
    }

    private static bool AcceptsMissingClientCertificate(SslServerAuthenticationOptions options)
    {
        RemoteCertificateValidationCallback callback = options.RemoteCertificateValidationCallback;
        return callback != null && callback(null, null, null, SslPolicyErrors.RemoteCertificateNotAvailable);
    }

    private static SslServerAuthenticationOptions ServerOptions(SslHandler handler)
    {
        return handler.ServerOptions();
    }
}
