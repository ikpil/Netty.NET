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
using System.Security.Authentication;
using System.Security.Cryptography;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Ssl.SslHandler;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class ReferenceCountedOpenSslEngineTest : OpenSslEngineTest
{
    public ReferenceCountedOpenSslEngineTest(CredentialCerts certs) : base(certs)
    {
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void TestNotLeakOnException(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        try
        {
            Assert.Throws<ArgumentNullException>(() => context.NewEngine(null));
            Assert.Equal(1, context.RefCnt());
        }
        finally
        {
            Assert.True(context.Release());
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void ParentContextIsRetainedByChildEngines(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        Assert.Equal(2, context.RefCnt());
        context.Release();
        Assert.Equal(1, context.RefCnt());
        engine.Release();
        Assert.Equal(0, context.RefCnt());
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2", false)]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2", true)]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3", false)]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3", true)]
    public void HandshakeAndTransfer(string cipher, string protocol, bool useTasks)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            ciphers: [cipher], useTasks: useTasks);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost",
            ciphers: [cipher], useTasks: useTasks);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            client.SetEnabledCipherSuites([cipher]);
            Assert.Contains(cipher, client.GetEnabledCipherSuites());
            Assert.Contains(cipher, client.GetSupportedCipherSuites());
            Assert.Contains(protocol, client.GetSupportedProtocols());
            var session = client.GetSession();
            Assert.Equal(SslUtils.INVALID_CIPHER, session.GetCipherSuite());
            session.PutValue("key", true);
            Assert.Throws<InvalidOperationException>(() => client.GetOcspResponse());
            Assert.Empty(client.GetSession().GetStatusResponses());
            int tasks = Handshake(client, server);
            Assert.Same(session, client.GetSession());
            Assert.Null(session.GetValue("key"));
            Assert.Same(clientCtx.SessionContext(), session.GetSessionContext());
            Assert.Equal("localhost", session.GetPeerHost());
            Assert.Equal(443, session.GetPeerPort());
            Assert.True(session.IsValid());
            Assert.True(session.GetCreationTime() > 0);
            Assert.True(session.GetLastAccessedTime() > 0);
            Assert.True(session.GetPacketBufferSize() > 0);
            Assert.True(session.GetApplicationBufferSize() > 0);
            Assert.NotSame(session.GetId(), session.GetId());
            Assert.Equal(session.GetNamedGroup(), server.GetSession().GetNamedGroup());
            Assert.Equal(useTasks, tasks > 0);
            Assert.Equal(protocol, client.GetSession().GetProtocol());
            Assert.Equal(protocol, server.GetSession().GetProtocol());
            var connection = serverCtx.Ctx.State.Engines.Get(server.SslPointer());
            IntPtr nativeSession = LibSsl.Functions.SSL_get_session(connection);
            Assert.NotEqual(IntPtr.Zero, nativeSession);
            Assert.Equal(OpenSsl.IsBoringSSL() && protocol == "TLSv1.3", SSLSession.ShouldBeSingleUse(nativeSession));
            Assert.Equal(cipher, client.GetSession().GetCipherSuite());
            using var peerCertificate = Assert.Single(client.GetSession().GetPeerCertificates());
            Assert.Equal(cert.RawData, peerCertificate.RawData);
            Assert.Throws<AuthenticationException>(() => client.BeginHandshake());

            byte[] encrypted = new byte[32768];
            byte[] plain = new byte[32768];
            byte[] message = [10, 11, 12, 13];
            Assert.Equal(Status.BUFFER_OVERFLOW, client.Wrap(message, new byte[2]).GetStatus());
            var wrapped = client.Wrap(message, encrypted);
            Assert.Equal(message.Length, wrapped.BytesConsumed());
            var packet = encrypted.AsMemory(0, wrapped.BytesProduced());
            Assert.Equal(Status.BUFFER_UNDERFLOW, server.Unwrap(packet[..4], plain).GetStatus());
            Assert.Equal(Status.BUFFER_OVERFLOW, server.Unwrap(packet, new byte[1]).GetStatus());
            var unwrapped = server.Unwrap(packet, plain);
            Assert.Equal(packet.Length, unwrapped.BytesConsumed());
            Assert.Equal(message, plain[..unwrapped.BytesProduced()]);
            client.CloseOutbound();
            var close = client.Wrap([], encrypted);
            Assert.Equal(Status.CLOSED, close.GetStatus());
            Assert.True(close.BytesProduced() > 0);
            Assert.Equal(Status.CLOSED, server.Unwrap(encrypted.AsMemory(0, close.BytesProduced()), plain).GetStatus());
            Assert.True(server.IsInboundDone());
            var response = server.Wrap([], encrypted);
            Assert.True(response.BytesProduced() > 0);
            var remaining = encrypted.AsMemory(0, response.BytesProduced());
            while (!remaining.IsEmpty)
            {
                var read = client.Unwrap(remaining, plain);
                Assert.InRange(read.BytesConsumed(), 1, remaining.Length);
                Assert.Equal(0, read.BytesProduced());
                remaining = remaining[read.BytesConsumed()..];
            }

            Assert.True(client.IsInboundDone());
            Assert.True(server.IsOutboundDone());
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    [Fact]
    public void PeerChainsKeepLeafFirstAfterEngineRelease()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var root = new CertificateBuilder().Rsa2048().Subject("cn=root")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        var leaf = new CertificateBuilder().Rsa2048().Subject("cn=localhost").BuildIssuedBy(root);
        using var ca = root.GetCertificate();
        using var rootKey = (AsymmetricAlgorithm)root.GetKeyPair();
        using var cert = leaf.GetCertificate();
        using var key = (AsymmetricAlgorithm)leaf.GetKeyPair();
        var clientCtx = new ReferenceCountedOpenSslClientContext([ca], keyCertChain: [cert, ca], key: key);
        var serverCtx = new ReferenceCountedOpenSslServerContext([ca], keyCertChain: [cert, ca], key: key,
            clientAuth: ClientAuth.REQUIRE);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        var sessions = new[] { client.GetSession(), server.GetSession() };
        try
        {
            Handshake(client, server);
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }

        foreach (var session in sessions)
        {
            var chain = session.GetPeerCertificates();
            try
            {
                Assert.Equal(2, chain.Length);
                Assert.Equal(cert.RawData, chain[0].RawData);
                Assert.Equal(ca.RawData, chain[1].RawData);
                Assert.Equal(cert.SubjectName.RawData, session.GetPeerPrincipal().RawData);
                Assert.Equal(cert.SubjectName.RawData, session.GetLocalPrincipal().RawData);
            }
            finally
            {
                foreach (var item in chain)
                {
                    item.Dispose();
                }
            }
        }
    }

    [Theory]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.3", true)]
    [InlineData("TLSv1.3", false)]
    public void GetStatusResponses(string protocol, bool staple)
    {
        Assert.SkipUnless(OpenSsl.IsProtocolSupported(protocol), "Protocol unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            protocols: [protocol], enableOcsp: true);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost",
            protocols: [protocol], enableOcsp: true);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            // DER OCSPResponse with responseStatus tryLater.
            byte[] response = [0x30, 0x03, 0x0a, 0x01, 0x03];
            Assert.Throws<InvalidOperationException>(() => server.GetOcspResponse());
            Assert.Throws<InvalidOperationException>(() => client.SetOcspResponse(response));
            if (staple)
            {
                server.SetOcspResponse(response);
            }

            Handshake(client, server);
            Assert.Equal(protocol, client.GetSession().GetProtocol());
            Assert.Empty(server.GetSession().GetStatusResponses());
            if (staple)
            {
                Assert.Equal(response, client.GetOcspResponse());
                var first = Assert.Single(client.GetSession().GetStatusResponses());
                Assert.Equal(response, first);
                first[0] = 0;
                Assert.Equal(response, Assert.Single(client.GetSession().GetStatusResponses()));
            }
            else
            {
                Assert.Null(client.GetOcspResponse());
                Assert.Empty(client.GetSession().GetStatusResponses());
            }

            client.Shutdown();
            Assert.Empty(client.GetOcspResponse());
            Assert.Empty(client.GetSession().GetStatusResponses());
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    [Fact]
    public void SendVerificationAlertBeforeThrowing()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key, useTasks: false);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost", useTasks: false);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "wrong.example", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            var matching = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
            var peer = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Handshake(matching, peer);
                using var peerCertificate = Assert.Single(matching.GetSession().GetPeerCertificates());
                Assert.Equal(cert.RawData, peerCertificate.RawData);
            }
            finally
            {
                matching.Release();
                peer.Release();
            }

            client.BeginHandshake();
            server.BeginHandshake();
            Pump(client, server);
            byte[] buffer = new byte[65536];
            byte[] plain = new byte[65536];
            var output = server.Wrap([], buffer);
            var input = buffer.AsMemory(0, output.BytesProduced());
            while (!input.IsEmpty && client.GetHandshakeStatus() != HandshakeStatus.NEED_WRAP)
            {
                var read = client.Unwrap(input, plain);
                Assert.True(read.BytesConsumed() > 0);
                input = input[read.BytesConsumed()..];
            }

            Assert.Equal(HandshakeStatus.NEED_WRAP, client.GetHandshakeStatus());
            var empty = client.Wrap([], Memory<byte>.Empty);
            Assert.Equal(Status.BUFFER_OVERFLOW, empty.GetStatus());
            Assert.Equal(HandshakeStatus.NEED_WRAP, empty.GetHandshakeStatus());
            Assert.Equal(0, empty.BytesConsumed());
            Assert.Equal(0, empty.BytesProduced());
            var alert = client.Wrap([], buffer);
            Assert.Equal(HandshakeStatus.NEED_WRAP, alert.GetHandshakeStatus());
            Assert.True(alert.BytesProduced() > 0);
            var failure = Assert.Throws<AuthenticationException>(() => client.Wrap([], buffer));
            Assert.Contains("RemoteCertificateNameMismatch", failure.InnerException.Message);
            Assert.Throws<AuthenticationException>(() =>
            {
                var remaining = buffer.AsMemory(0, alert.BytesProduced());
                while (!remaining.IsEmpty)
                {
                    var read = server.Unwrap(remaining, plain);
                    Assert.InRange(read.BytesConsumed(), 1, remaining.Length);
                    Assert.Equal(0, read.BytesProduced());
                    remaining = remaining[read.BytesConsumed()..];
                }
            });
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SplitHeaderAndScatterPlaintext(bool compatibility)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var contexts = new OpenSslSessionCacheTest.Contexts();
        var client = contexts.Client.NewEngine0(UnpooledByteBufAllocator.Default, "localhost", 443, compatibility);
        var server = contexts.Server.NewEngine0(UnpooledByteBufAllocator.Default, null, -1, compatibility);
        try
        {
            Handshake(client, server);
            byte[] message = [1, 2, 3, 4, 5, 6, 7];
            ReadOnlyMemory<byte>[] sources = [default, message.AsMemory(0, 3), default, message.AsMemory(3)];
            byte[] encrypted = new byte[32768];
            var wrapped = client.Wrap(sources, 1, 3, encrypted);
            int expected = compatibility ? 3 : message.Length;
            Assert.Equal(expected, wrapped.BytesConsumed());
            var packet = encrypted.AsMemory(0, wrapped.BytesProduced());
            Memory<byte>[] input = [default, packet[..2], default, packet[2..6], packet[6..]];
            byte[] plain = new byte[32768];
            Memory<byte>[] output = [default, plain.AsMemory(0, 1), default, plain.AsMemory(1)];
            var result = server.Unwrap(input, 1, 4, output, 1, 3);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(packet.Length, result.BytesConsumed());
            Assert.Equal(expected, result.BytesProduced());
            Assert.Equal(message[..expected], plain[..expected]);
        }
        finally
        {
            client.Release();
            server.Release();
        }
    }

    [Fact]
    public void ShutdownDoesNotReleaseParentUntilDeallocation()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext();
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default, "www.example.com", 443);
        var engines = context.Ctx.State.Engines;
        var pointer = engine.SslPointer();
        Assert.NotNull(engines.Get(pointer));
        Assert.False(context.Release());
        engine.Retain();
        engine.Shutdown();
        Assert.Null(engines.Get(pointer));
        Assert.Equal(IntPtr.Zero, engine.SslPointer());
        Assert.True(engine.IsInboundDone());
        Assert.True(engine.IsOutboundDone());
        Assert.False(engine.Release());
        Assert.Equal(1, context.RefCnt());
        Assert.True(engine.Release());
        Assert.Equal(0, context.RefCnt());
    }
}
