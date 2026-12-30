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
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Ssl.Tcnative.CertificateVerifier;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslErrorTest
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (bool serverProduceError in new[] { false, true })
        {
            for (int i = 0; i < 7; i++)
            {
                yield return [serverProduceError, i];
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TestCorrectAlert(bool serverProduceError, int index)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var reason = (CertPathValidatorException.BasicReason)(index % 3);
        Exception failure = new CertPathValidatorException(reason);
        if (index == 6)
        {
            failure = new CryptographicException("Certificate not trusted");
        }
        else if (index >= 3)
        {
            failure = new CryptographicException("Path validation failed", failure);
        }

        using var serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using var clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        SSLContext.SetOptions(serverCtx, SSL.SSL_OP_NO_TLSV1_3);
        SSLContext.SetVerify(serverCtx, SSL.SSL_CVERIFY_REQUIRED, 10);
        SSLContext.SetVerify(clientCtx, SSL.SSL_CVERIFY_OPTIONAL, 10);
        var rejected = new TrustManager(failure);
        var trusted = new TrustManager(null);
        ReferenceCountedOpenSslContext.SetVerifyCallback(serverCtx, serverProduceError ? rejected : trusted);
        ReferenceCountedOpenSslContext.SetVerifyCallback(clientCtx, serverProduceError ? trusted : rejected);
        using var client = SSL.NewSSL(clientCtx, false);
        using var server = SSL.NewSSL(serverCtx, true);
        var clientBio = SSL.BioNewByteBuffer(client, 65536);
        var serverBio = SSL.BioNewByteBuffer(server, 65536);
        byte[] serverCert = SetKeyMaterial(server);
        byte[] clientCert = SetKeyMaterial(client);
        Memory<byte> empty = new byte[1].AsMemory(0, 0);
        Assert.False(DoHandshake(client, clientBio, ref empty));
        Memory<byte> request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
        Assert.False(DoHandshake(server, serverBio, ref request));
        Memory<byte> response = OpenSslByteBufferHandshakeTest.Flush(serverBio);

        if (serverProduceError)
        {
            Assert.False(DoHandshake(client, clientBio, ref response));
            response = OpenSslByteBufferHandshakeTest.Flush(clientBio);
        }

        var sender = serverProduceError ? server : client;
        var senderBio = serverProduceError ? serverBio : clientBio;
        FailHandshake(sender, senderBio, response);
        Assert.Same(failure, sender.PendingException);
        Assert.Equal(serverProduceError, rejected.ClientChecked);
        Assert.Equal(serverProduceError ? clientCert : serverCert, rejected.Peer);
        Assert.NotEmpty(rejected.Auth);

        Memory<byte> alert = OpenSslByteBufferHandshakeTest.Flush(senderBio);
        Assert.False(alert.IsEmpty);
        string message = FailHandshake(serverProduceError ? client : server,
            serverProduceError ? clientBio : serverBio, alert);
        if (index == 6)
        {
            Assert.Contains("bad", message);
        }
        else if (reason == CertPathValidatorException.BasicReason.NotYetValid)
        {
            Assert.True(message.Contains("expired") || message.Contains("bad"), message);
        }
        else
        {
            Assert.Contains(reason == CertPathValidatorException.BasicReason.Expired ? "expired" : "revoked", message);
        }
    }

    private static string FailHandshake(SSL.Connection engine, ByteBufferBio bio, Memory<byte> input)
    {
        SSL.BioSetByteBuffer(bio, input, input.Length, false);
        try
        {
            int result = SSL.DoHandshake(engine);
            Assert.True(result < 0);
            Assert.Equal(1, SSL.GetError(engine, result));
            return SSL.GetLastError().ToLowerInvariant();
        }
        finally
        {
            SSL.BioClearByteBuffer(bio);
            SSL.ClearError();
        }
    }

    [Fact]
    public void VerifyRequiresLiveEngineAndPreservesExplicitError()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using var engine = SSL.NewSSL(ctx, false);
        IntPtr ssl = engine.DangerousGetHandle();
        var failure = new OpenSslCertificateException(X509_V_ERR_CERT_REJECTED);
        var verifier = new TrustManagerVerifyCallback(ctx.State.Engines, new TrustManager(failure), false);
        byte[][] chain = [SetKeyMaterial(engine)];
        Assert.Equal(X509_V_ERR_CERT_REJECTED, verifier.Verify(ssl, chain, "RSA"));
        Assert.Same(failure, engine.PendingException);
        var unexpected = new InvalidOperationException();
        var second = new TrustManagerVerifyCallback(ctx.State.Engines, new TrustManager(unexpected), false);
        Assert.Equal(X509_V_ERR_UNSPECIFIED, second.Verify(ssl, chain, "RSA"));
        Assert.Same(failure, engine.PendingException);
        Assert.Same(unexpected, Assert.Single(ThrowableUtil.GetSuppressed(failure)));
        if (OpenSsl.IsAvailable())
        {
            Assert.Throws<ArgumentException>(() => new OpenSslCertificateException(-1));
        }
        else
        {
            Assert.Equal(-1, new OpenSslCertificateException(-1).ErrorCode());
        }
        engine.Dispose();
        Assert.Equal(X509_V_ERR_UNSPECIFIED, verifier.Verify(ssl, [], "RSA"));
    }

    [Theory]
    [InlineData(true, "localhost", false, X509_V_OK)]
    [InlineData(true, "wrong.example", false, X509_V_ERR_CERT_UNTRUSTED)]
    [InlineData(false, "localhost", false, X509_V_ERR_CERT_UNTRUSTED)]
    [InlineData(true, "localhost", true, X509_V_ERR_CERT_UNTRUSTED)]
    public void ExtendedTrustManagerChecksPolicyAndCallback(bool trustPeer, string host, bool reject, int expected)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using var engine = SSL.NewSSL(ctx, false);
        byte[] peer = SetKeyMaterial(engine);
        using var anchor = X509CertificateLoader.LoadCertificate(peer);
        var policy = SslContext.BuildTrustManagerFactory(trustPeer ? [anchor] : Array.Empty<X509Certificate2>(), null, null);
        var manager = new OpenSslX509TrustManager(policy, reject ? (_, _, _, _) => false : null, host);
        ReferenceCountedOpenSslContext.SetVerifyCallback(ctx, manager);
        Assert.Equal(expected, ctx.State.Verifier.Verify(engine.DangerousGetHandle(), [peer], "RSA"));
        if (expected == X509_V_OK)
        {
            Assert.Null(engine.PendingException);
        }
        else
        {
            Assert.IsType<CryptographicException>(engine.PendingException);
        }
    }

    private sealed class TrustManager : IX509TrustManager
    {
        private readonly Exception _failure;

        internal bool ClientChecked { get; private set; }
        internal byte[] Peer { get; private set; }
        internal string Auth { get; private set; }

        internal TrustManager(Exception failure)
        {
            _failure = failure;
        }

        public void CheckClientTrusted(X509Certificate2[] chain, string authType)
        {
            ClientChecked = true;
            Check(chain, authType);
        }

        public void CheckServerTrusted(X509Certificate2[] chain, string authType)
        {
            Check(chain, authType);
        }

        private void Check(X509Certificate2[] chain, string authType)
        {
            Peer = chain[0].RawData;
            Auth = authType;
            if (_failure != null)
            {
                throw _failure;
            }
        }

        public X509Certificate2[] GetAcceptedIssuers()
        {
            return Array.Empty<X509Certificate2>();
        }
    }
}
