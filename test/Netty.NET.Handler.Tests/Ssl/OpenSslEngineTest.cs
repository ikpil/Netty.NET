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
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SSLEngineTestParam = Netty.NET.Handler.Tests.Ssl.SSLEngineTest.SSLEngineTestParam;
using BufferType = Netty.NET.Handler.Tests.Ssl.SSLEngineTest.BufferType;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Channels.Embedded;
using static Netty.NET.Handler.Ssl.SslHandler;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public abstract class OpenSslEngineTest : IClassFixture<OpenSslEngineTest.CredentialCerts>
{
    public sealed class CredentialCerts : IDisposable
    {
        internal readonly AsymmetricAlgorithm RsaKey;
        internal readonly X509Certificate2 RsaCert;
        internal readonly AsymmetricAlgorithm EcdsaKey;
        internal readonly X509Certificate2 EcdsaCert;

        public CredentialCerts()
        {
            if (!IOpenSslCredential.IsAvailable())
            {
                return;
            }

            var rsa = new CertificateBuilder().Subject("cn=rsa.localhost").Rsa2048()
                .SetIsCertificateAuthority(true).BuildSelfSigned();
            var ecdsa = new CertificateBuilder().Subject("cn=ecdsa.localhost").Ecp256()
                .SetIsCertificateAuthority(true).BuildSelfSigned();
            RsaKey = (AsymmetricAlgorithm)rsa.GetKeyPair();
            RsaCert = rsa.GetCertificate();
            EcdsaKey = (AsymmetricAlgorithm)ecdsa.GetKeyPair();
            EcdsaCert = ecdsa.GetCertificate();
        }

        public void Dispose()
        {
            RsaKey?.Dispose();
            RsaCert?.Dispose();
            EcdsaKey?.Dispose();
            EcdsaCert?.Dispose();
        }
    }

    private readonly CredentialCerts _certs;

    protected OpenSslEngineTest(CredentialCerts certs)
    {
        _certs = certs;
    }

    private const string PREFERRED_APPLICATION_LEVEL_PROTOCOL = "my-protocol-http2";
    private const string FALLBACK_APPLICATION_LEVEL_PROTOCOL = "my-protocol-http1_1";

    private static ApplicationProtocolConfig AcceptingNegotiator(params string[] protocols)
    {
        return new ApplicationProtocolConfig(ApplicationProtocolConfig.Protocol.ALPN,
            ApplicationProtocolConfig.SelectorFailureBehavior.NO_ADVERTISE,
            ApplicationProtocolConfig.SelectedListenerFailureBehavior.ACCEPT, protocols);
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestNpn(SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        string version = OpenSsl.VersionString();
        Assert.SkipUnless(!version.StartsWith("LibreSSL ", StringComparison.Ordinal)
            || !Version.TryParse(version[9..], out var number) || number < new Version(2, 6, 1),
            "LibreSSL 2.6.1 removed NPN support.");
        var apn = new ApplicationProtocolConfig(ApplicationProtocolConfig.Protocol.NPN,
            ApplicationProtocolConfig.SelectorFailureBehavior.NO_ADVERTISE,
            ApplicationProtocolConfig.SelectedListenerFailureBehavior.ACCEPT, PREFERRED_APPLICATION_LEVEL_PROTOCOL);
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        // NPN is not reliably supported with TLS 1.3 (openssl/openssl#3665).
        var server = OpenSslEngineTestParam.WrapContext(param,
            SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                .SslProvider(provider).Protocols("TLSv1.2").ApplicationProtocolConfig(apn).Build());
        ReferenceCountedOpenSslContext client = null;
        try
        {
            client = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(cert.GetCertificate()).EndpointIdentificationAlgorithm(null)
                .SslProvider(provider).Protocols("TLSv1.2").ApplicationProtocolConfig(apn).Build());
            RunHandlerTest(client, server, PREFERRED_APPLICATION_LEVEL_PROTOCOL, param);
        }
        finally
        {
            client?.Release();
            server.Release();
        }
    }

    [Theory]
    [InlineData("TLSv1.2")]
    [InlineData("TLSv1.3")]
    public void TestAlpn(string protocol)
    {
        var apn = AcceptingNegotiator(PREFERRED_APPLICATION_LEVEL_PROTOCOL);
        RunTest(protocol, apn, apn, PREFERRED_APPLICATION_LEVEL_PROTOCOL);
    }

    [Theory]
    [InlineData("TLSv1.2")]
    [InlineData("TLSv1.3")]
    public void TestAlpnCompatibleProtocolsDifferentClientOrder(string protocol)
    {
        var clientApn = AcceptingNegotiator(FALLBACK_APPLICATION_LEVEL_PROTOCOL, PREFERRED_APPLICATION_LEVEL_PROTOCOL);
        var serverApn = AcceptingNegotiator(PREFERRED_APPLICATION_LEVEL_PROTOCOL, FALLBACK_APPLICATION_LEVEL_PROTOCOL);
        RunTest(protocol, serverApn, clientApn, PREFERRED_APPLICATION_LEVEL_PROTOCOL);
    }

    [Theory]
    [InlineData("TLSv1.2", true, false)]
    [InlineData("TLSv1.2", false, true)]
    [InlineData("TLSv1.2", true, true)]
    [InlineData("TLSv1.3", true, false)]
    [InlineData("TLSv1.3", false, true)]
    [InlineData("TLSv1.3", true, true)]
    public void TestAlpnNoSelection(string protocol, bool serverOffers, bool clientOffers)
    {
        var serverApn = serverOffers ? AcceptingNegotiator(PREFERRED_APPLICATION_LEVEL_PROTOCOL) : null;
        var clientApn = clientOffers
            ? AcceptingNegotiator(FALLBACK_APPLICATION_LEVEL_PROTOCOL)
            : ApplicationProtocolConfig.DISABLED;
        RunTest(protocol, serverApn, clientApn, null);
    }

    [Fact]
    public void TestAlpnFailureBehaviors()
    {
        var selector = new ApplicationProtocolConfig(ApplicationProtocolConfig.Protocol.ALPN,
            ApplicationProtocolConfig.SelectorFailureBehavior.FATAL_ALERT,
            ApplicationProtocolConfig.SelectedListenerFailureBehavior.ACCEPT, "h2");
        var listener = new ApplicationProtocolConfig(ApplicationProtocolConfig.Protocol.ALPN,
            ApplicationProtocolConfig.SelectorFailureBehavior.NO_ADVERTISE,
            ApplicationProtocolConfig.SelectedListenerFailureBehavior.FATAL_ALERT, "h2");
        Assert.Throws<NotSupportedException>(() => ReferenceCountedOpenSslContext.ToNegotiator(selector));
        Assert.Throws<NotSupportedException>(() => ReferenceCountedOpenSslContext.ToNegotiator(listener));
    }

    private static void RunTest(string protocol, ApplicationProtocolConfig serverApn,
        ApplicationProtocolConfig clientApn, string expectedApplicationProtocol)
    {
        Assert.SkipUnless(OpenSsl.IsAlpnSupported(), "ALPN unavailable.");
        Assert.True(SslProvider.IsAlpnSupported(SslProvider.OPENSSL_REFCNT));
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            protocols: [protocol], apn: serverApn);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost",
            protocols: [protocol], apn: clientApn);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            VerifyApplicationLevelProtocol(client, null);
            VerifyApplicationLevelProtocol(server, null);
            Handshake(client, server);
            Assert.Equal(protocol, client.GetSession().GetProtocol());
            WriteAndVerifyReceived("I am a client", client, server);
            WriteAndVerifyReceived("I am a server", server, client);
            VerifyApplicationLevelProtocol(client, expectedApplicationProtocol);
            VerifyApplicationLevelProtocol(server, expectedApplicationProtocol);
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
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestAlpnWithHandlers(string protocol, bool useTasks)
    {
        Assert.SkipUnless(OpenSsl.IsAlpnSupported(), "ALPN unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            protocols: [protocol], useTasks: useTasks, apn: AcceptingNegotiator("h2", "http/1.1"));
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], protocols: [protocol],
            useTasks: useTasks, apn: AcceptingNegotiator("http/1.1", "h2"));
        try
        {
            RunHandlerTest(clientCtx, serverCtx);
            Assert.Equal(1, clientCtx.RefCnt());
            Assert.Equal(1, serverCtx.RefCnt());
        }
        finally
        {
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    [Theory]
    [InlineData("TLSv1.2", true, false)]
    [InlineData("TLSv1.3", true, true)]
    [InlineData("TLSv1.2", false, true)]
    [InlineData("TLSv1.3", false, false)]
    public void TestPublicOpenSslProvider(string protocol, bool referenceCounted, bool useTasks)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        Assert.True(SslProvider.IsOptionSupported(provider, OpenSslContextOption.USE_TASKS));
        Assert.Equal(OpenSsl.IsTlsv13Supported(), SslProvider.IsTlsv13Supported(provider));
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (RSA)bundle.GetKeyPair();
        using var identity = cert.CopyWithPrivateKey(key);
        var factory = SslStreamCertificateContext.Create(identity, null, offline: true);
        var serverBuilder = useTasks ? SslContextBuilder.ForServer(factory) : SslContextBuilder.ForServer(key, cert);
        bool selected = false;
        if (!referenceCounted && !useTasks)
        {
            serverBuilder = SslContextBuilder.ForServer((_, _) =>
            {
                selected = true;
                return identity;
            });
        }

        var server = serverBuilder.SslProvider(provider).Protocols(protocol)
            .Option(OpenSslContextOption.USE_TASKS, useTasks)
            .ApplicationProtocolConfig(AcceptingNegotiator("h2", "http/1.1")).Build();
        try
        {
            var client = SslContextBuilder.ForClient().SslProvider(provider).TrustManager(cert)
                .Protocols(protocol).Option(OpenSslContextOption.USE_TASKS, useTasks)
                .ApplicationProtocolConfig(AcceptingNegotiator("http/1.1", "h2")).Build();
            try
            {
                Assert.Equal(referenceCounted ? typeof(ReferenceCountedOpenSslClientContext) : typeof(OpenSslClientContext),
                    client.GetType());
                Assert.Equal(referenceCounted ? typeof(ReferenceCountedOpenSslServerContext) : typeof(OpenSslServerContext),
                    server.GetType());
                var engine = ((ReferenceCountedOpenSslContext)client).NewEngine(UnpooledByteBufAllocator.Default);
                try
                {
                    Assert.Equal(referenceCounted ? typeof(ReferenceCountedOpenSslEngine) : typeof(OpenSslEngine),
                        engine.GetType());
                }
                finally
                {
                    Assert.True(engine.Release());
                }

                RunHandlerTest(client, server);
                Assert.Equal(!referenceCounted && !useTasks, selected);
            }
            finally
            {
                Assert.True(ReferenceCountUtil.Release(client));
            }
        }
        finally
        {
            Assert.True(ReferenceCountUtil.Release(server));
        }
    }

    private sealed class PendingTasks : Queue<Action>, IExecutor
    {
        public void Execute(Action command)
        {
            Enqueue(command);
        }
    }

    private static void RunHandlerTest(SslContext clientCtx, SslContext serverCtx, string expected = "h2",
        SSLEngineTestParam param = null)
    {
        var tasks = param?.Delegate() == true ? new PendingTasks() : null;
        var alloc = UnpooledByteBufAllocator.Default;
        var clientHandler = param == null
            ? clientCtx.NewHandler(alloc, "localhost", 443)
            : tasks == null ? clientCtx.NewHandler(alloc) : clientCtx.NewHandler(alloc, tasks);
        var serverHandler = tasks == null ? serverCtx.NewHandler(alloc) : serverCtx.NewHandler(alloc, tasks);
        var client = new EmbeddedChannel(clientHandler);
        var server = new EmbeddedChannel(serverHandler);
        try
        {
            for (int i = 0; i < 20; i++)
            {
                while (tasks != null && tasks.TryDequeue(out var task))
                {
                    task();
                }

                Transfer(client, server);
                Transfer(server, client);
                if (clientHandler.HandshakeTask().IsCompleted && serverHandler.HandshakeTask().IsCompleted)
                {
                    break;
                }
            }

            Assert.True(clientHandler.HandshakeTask().IsCompletedSuccessfully, clientHandler.HandshakeTask().Exception?.ToString());
            Assert.True(serverHandler.HandshakeTask().IsCompletedSuccessfully, serverHandler.HandshakeTask().Exception?.ToString());
            WriteAndVerifyReceived("I am a client", client, server, param);
            WriteAndVerifyReceived("I am a server", server, client, param);
            Assert.Equal(expected, clientHandler.ApplicationProtocol());
            Assert.Equal(expected, serverHandler.ApplicationProtocol());
        }
        finally
        {
            client.FinishAndReleaseAll();
            server.FinishAndReleaseAll();
        }
    }

    private static void Transfer(EmbeddedChannel sender, EmbeddedChannel receiver)
    {
        sender.RunPendingTasks();
        while (sender.ReadOutbound<ByteBuf>() is { } encrypted)
        {
            if (encrypted.ReadableBytes() > 4)
            {
                receiver.WriteInbound(encrypted.ReadRetainedSlice(4));
            }

            receiver.WriteInbound(encrypted);
        }
        receiver.RunPendingTasks();
    }

    private static void WriteAndVerifyReceived(string text, EmbeddedChannel sender, EmbeddedChannel receiver,
        SSLEngineTestParam param)
    {
        byte[] message = Encoding.ASCII.GetBytes(text);
        var data = param == null ? Unpooled.WrappedBuffer(message) : AllocateBuffer(param.Type(), message.Length).WriteBytes(message);
        Assert.True(sender.WriteOutbound(data));
        Transfer(sender, receiver);
        var received = receiver.ReadInbound<ByteBuf>();
        Assert.NotNull(received);
        try
        {
            Assert.Equal(message, ByteBufUtil.GetBytes(received));
        }
        finally
        {
            received.Release();
        }
    }

    private static void WriteAndVerifyReceived(string text, ReferenceCountedOpenSslEngine sender,
        ReferenceCountedOpenSslEngine receiver)
    {
        byte[] message = Encoding.ASCII.GetBytes(text);
        byte[] encrypted = new byte[sender.GetSession().GetPacketBufferSize()];
        byte[] plain = new byte[receiver.GetSession().GetApplicationBufferSize()];
        var wrapped = sender.Wrap(message, encrypted);
        Assert.Equal(Status.OK, wrapped.GetStatus());
        Assert.Equal(message.Length, wrapped.BytesConsumed());
        var packet = encrypted.AsMemory(0, wrapped.BytesProduced());
        // BoringSSL can send TLS 1.3 session tickets with the first application write.
        int produced = 0;
        while (!packet.IsEmpty)
        {
            var read = receiver.Unwrap(packet, plain.AsSpan(produced));
            Assert.Equal(Status.OK, read.GetStatus());
            Assert.InRange(read.BytesConsumed(), 1, packet.Length);
            packet = packet[read.BytesConsumed()..];
            produced += read.BytesProduced();
        }

        Assert.Equal(message, plain[..produced]);
    }

    private static void VerifyApplicationLevelProtocol(ReferenceCountedOpenSslEngine engine, string expected)
    {
        Assert.Equal(expected, engine.GetNegotiatedApplicationProtocol());
        Assert.Equal(expected, engine.GetApplicationProtocol());
        Assert.Equal(expected, engine.GetHandshakeApplicationProtocol());
    }

    private sealed class SSLSessionBindingEventValue : ISslSessionBindingListener
    {
        internal SslSessionBindingEvent BoundEvent;
        internal SslSessionBindingEvent UnboundEvent;

        public void ValueBound(SslSessionBindingEvent evt)
        {
            Assert.Null(BoundEvent);
            BoundEvent = evt;
        }

        public void ValueUnbound(SslSessionBindingEvent evt)
        {
            Assert.Null(UnboundEvent);
            UnboundEvent = evt;
        }
    }

    [Theory]
    [InlineData("TLSv1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", false, false)]
    [InlineData("TLSv1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", false, true)]
    [InlineData("TLSv1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", true, false)]
    [InlineData("TLSv1.2", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", true, true)]
    [InlineData("TLSv1.3", "TLS_AES_128_GCM_SHA256", false, false)]
    [InlineData("TLSv1.3", "TLS_AES_128_GCM_SHA256", false, true)]
    [InlineData("TLSv1.3", "TLS_AES_128_GCM_SHA256", true, false)]
    [InlineData("TLSv1.3", "TLS_AES_128_GCM_SHA256", true, true)]
    public void TestSessionAfterHandshake(string protocol, string cipher, bool useKeyManagerFactory, bool mutualAuth)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var manager = useKeyManagerFactory ? new SingleKeyManager([cert], key) : null;
        var policy = SslContext.BuildTrustManagerFactory([cert], null, null);
        var trust = new OpenSslX509TrustManager(policy, (sender, _, _, errors) =>
        {
            var ssl = Assert.IsType<SSL.Connection>(sender);
            var session = ssl.ExtendedSession.Engine.GetHandshakeSession();
            Assert.Same(ssl.ExtendedSession, session);
            Assert.Empty(session.GetValueNames());
            session.PutValue("handshake", true);
            return errors == SslPolicyErrors.None;
        }, null);
        var clientCtx = new ReferenceCountedOpenSslClientContext(trustManager: trust,
            keyCertChain: mutualAuth && manager == null ? [cert] : null,
            key: mutualAuth && manager == null ? key : null, keyManager: mutualAuth ? manager : null,
            protocols: [protocol], ciphers: [cipher])
        {
            EndpointIdentificationAlgorithm = null
        };
        var serverCtx = new ReferenceCountedOpenSslServerContext(trustManager: trust,
            keyCertChain: manager == null ? [cert] : null, key: manager == null ? key : null,
            keyManager: manager, protocols: [protocol], ciphers: [cipher],
            clientAuth: mutualAuth ? ClientAuth.REQUIRE : ClientAuth.NONE);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            var clientSession = client.GetSession();
            var serverSession = server.GetSession();
            clientSession.PutValue("key", true);
            serverSession.PutValue("key", true);
            Assert.Equal(true, clientSession.GetValue("key"));
            Assert.Equal(true, serverSession.GetValue("key"));
            Handshake(client, server);

            foreach (var session in new[] { clientSession, serverSession })
            {
                Assert.Null(session.GetValue("key"));
                session.RemoveValue("key");
                Assert.Null(session.GetPeerHost());
                Assert.Equal(-1, session.GetPeerPort());
                Assert.True(session.GetCreationTime() > 0);
                Assert.True(session.GetLastAccessedTime() > 0);
                Assert.Equal(session.GetCreationTime(), session.GetLastAccessedTime());
                Assert.Equal(protocol, session.GetProtocol());
                Assert.Equal(cipher, session.GetCipherSuite());
                Assert.NotNull(session.GetId());
                Assert.True(session.GetApplicationBufferSize() > 0);
                Assert.True(session.GetPacketBufferSize() > 0);
                Assert.NotNull(session.GetSessionContext());
                if (ReferenceEquals(session, clientSession) || mutualAuth)
                {
                    Assert.Single(session.GetValueNames());
                    Assert.Equal(true, session.GetValue("handshake"));
                    session.RemoveValue("handshake");
                }

                Assert.Empty(session.GetValueNames());
                var value = new object();
                session.PutValue("test", value);
                Assert.Equal("test", Assert.Single(session.GetValueNames()));
                Assert.Same(value, session.GetValue("test"));
                session.RemoveValue("test");
                Assert.Empty(session.GetValueNames());
            }

            using var local = Assert.Single(serverSession.GetLocalCertificates());
            Assert.Equal(cert.RawData, local.RawData);
            Assert.False(local.HasPrivateKey);
            Assert.NotNull(serverSession.GetLocalPrincipal());
            Assert.Equal(mutualAuth, serverSession.HasPeerCertificates());
            if (mutualAuth)
            {
                using var clientLocal = Assert.Single(clientSession.GetLocalCertificates());
                using var serverPeer = Assert.Single(serverSession.GetPeerCertificates());
                using var serverChain = Assert.Single(serverSession.GetPeerCertificateChain());
                Assert.Equal(clientLocal.RawData, serverPeer.RawData);
                Assert.Equal(clientLocal.RawData, serverChain.GetRawCertData());
                Assert.NotNull(clientSession.GetLocalPrincipal());
                Assert.Equal(clientSession.GetLocalPrincipal().RawData, serverSession.GetPeerPrincipal().RawData);
            }
            else
            {
                Assert.Null(clientSession.GetLocalCertificates());
                Assert.Null(clientSession.GetLocalPrincipal());
                Assert.Throws<SslPeerUnverifiedException>(() => serverSession.GetPeerCertificates());
                Assert.Throws<SslPeerUnverifiedException>(() => serverSession.GetPeerCertificateChain());
                Assert.Throws<SslPeerUnverifiedException>(() => serverSession.GetPeerPrincipal());
            }

            using var clientPeer = Assert.Single(clientSession.GetPeerCertificates());
            using var clientChain = Assert.Single(clientSession.GetPeerCertificateChain());
            Assert.Equal(local.RawData, clientPeer.RawData);
            Assert.Equal(local.RawData, clientChain.GetRawCertData());
            Assert.Equal(serverSession.GetLocalPrincipal().RawData, clientSession.GetPeerPrincipal().RawData);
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
    [InlineData("TLSv1.2", "host_name.example.com", false)]
    [InlineData("TLSv1.3", "host_name.example.com", false)]
    [InlineData("TLSv1.2", "HostName.Example.COM", true)]
    [InlineData("TLSv1.3", "HostName.Example.COM", true)]
    [InlineData("TLSv1.2", "example..com", false)]
    [InlineData("TLSv1.3", "example..com", false)]
    [InlineData("TLSv1.2", null, false)]
    [InlineData("TLSv1.3", null, false)]
    public void TestRequestedServerNames(string protocol, string hostname, bool validHostname)
    {
        Assert.SkipUnless(OpenSsl.IsProtocolSupported(protocol), "Protocol unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyManager: new SingleKeyManager([cert], key),
            protocols: [protocol]);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], protocols: [protocol])
        {
            EndpointIdentificationAlgorithm = null
        };
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            if (hostname != null)
            {
                // Reproduce the wire name without client-side SNIHostName validation.
                SSL.SetTlsExtHostName(clientCtx.Ctx.State.Engines.Get(client.SslPointer()), hostname);
            }

            Handshake(client, server);
            var names = server.GetSession().GetRequestedServerNames();
            if (hostname == null)
            {
                Assert.Empty(names);
            }
            else
            {
                var name = Assert.Single(names);
                Assert.Equal(0, name.Type);
                Assert.Equal(Encoding.UTF8.GetBytes(hostname), name.GetEncoded());
                if (validHostname)
                {
                    Assert.Equal(new SniServerName(hostname.ToLowerInvariant()), name);
                    Assert.Equal(hostname, name.AsciiName);
                }
            }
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
    [InlineData("TLSv1.2")]
    [InlineData("TLSv1.3")]
    public void TestSupportedSignatureAlgorithms(string protocol)
    {
        Assert.SkipUnless(OpenSsl.IsProtocolSupported(protocol), "Protocol unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var manager = new TestKeyManager(new SingleKeyManager([cert], key));
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], keyManager: manager, protocols: [protocol]);
        var serverCtx = new ReferenceCountedOpenSslServerContext([cert], keyManager: manager, protocols: [protocol],
            clientAuth: ClientAuth.REQUIRE);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            Handshake(client, server);
            Assert.True(manager.ClientChecked);
            Assert.True(manager.ServerChecked);
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    private sealed class TestKeyManager : IX509ExtendedKeyManager
    {
        private readonly IX509KeyManager _manager;
        internal bool ClientChecked;
        internal bool ServerChecked;

        internal TestKeyManager(IX509KeyManager manager)
        {
            _manager = manager;
        }

        public string ChooseEngineClientAlias(string[] keyTypes, X500DistinguishedName[] issuers, SSL.Connection engine)
        {
            CheckAlgorithms(engine);
            ClientChecked = true;
            return _manager.ChooseClientAlias(keyTypes, issuers);
        }

        public string ChooseEngineServerAlias(string keyType, X500DistinguishedName[] issuers, SSL.Connection engine)
        {
            CheckAlgorithms(engine);
            ServerChecked = true;
            return _manager.ChooseServerAlias(keyType, issuers);
        }

        private static void CheckAlgorithms(SSL.Connection engine)
        {
            var session = engine.ExtendedSession.Engine.GetHandshakeSession();
            Assert.NotEmpty(session.GetPeerSupportedSignatureAlgorithms());
            Assert.NotEmpty(session.GetLocalSupportedSignatureAlgorithms());
            Assert.NotSame(session.GetPeerSupportedSignatureAlgorithms(), session.GetPeerSupportedSignatureAlgorithms());
            Assert.NotSame(session.GetLocalSupportedSignatureAlgorithms(), session.GetLocalSupportedSignatureAlgorithms());
        }

        public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
        {
            return null;
        }

        public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
        {
            return null;
        }

        public X509Certificate2[] GetCertificateChain(string alias)
        {
            return _manager.GetCertificateChain(alias);
        }

        public object GetPrivateKey(string alias)
        {
            return _manager.GetPrivateKey(alias);
        }
    }

    [Fact]
    public void TestSessionBindingEvent()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var contexts = new OpenSslSessionCacheTest.Contexts();
        var client = contexts.Client.NewEngine(UnpooledByteBufAllocator.Default);
        var server = contexts.Server.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            Handshake(client, server);
            var session = client.GetSession();
            Assert.Empty(session.GetValueNames());
            const string name = "name";
            const string name2 = "name2";
            var value1 = new SSLSessionBindingEventValue();
            session.PutValue(name, value1);
            AssertSSLSessionBindingEventValue(name, session, value1.BoundEvent);
            Assert.Null(value1.UnboundEvent);
            Assert.Single(session.GetValueNames());
            Assert.Same(value1, session.GetValue(name));

            session.PutValue(name2, "value");
            var value2 = new SSLSessionBindingEventValue();
            session.PutValue(name, value2);
            Assert.Equal(2, session.GetValueNames().Length);
            AssertSSLSessionBindingEventValue(name, session, value1.UnboundEvent);
            AssertSSLSessionBindingEventValue(name, session, value2.BoundEvent);
            Assert.Null(value2.UnboundEvent);
            Assert.Equal(2, session.GetValueNames().Length);

            session.RemoveValue(name);
            AssertSSLSessionBindingEventValue(name, session, value2.UnboundEvent);
            Assert.Single(session.GetValueNames());
            session.RemoveValue(name2);
        }
        finally
        {
            client.Release();
            server.Release();
        }
    }

    private static void AssertSSLSessionBindingEventValue(string name, ExtendedOpenSslSession session,
        SslSessionBindingEvent evt)
    {
        Assert.Equal(name, evt.Name);
        Assert.Same(session, evt.Session);
        Assert.Same(session, evt.Source);
    }

    [Fact]
    public void TestEnabledProtocolsAreNotSharedBetweenEngines()
    {
        Assert.SkipUnless(OpenSsl.IsTlsv13Supported(), "TLSv1.3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            protocols: ["TLSv1.3", "TLSv1.2", "TLSv1.3"]);
        ReferenceCountedOpenSslEngine first = null;
        ReferenceCountedOpenSslEngine second = null;
        try
        {
            first = context.NewEngine(UnpooledByteBufAllocator.Default);
            second = context.NewEngine(UnpooledByteBufAllocator.Default);
            string[] contextProtocols = ["SSLv2Hello", "TLSv1.3", "TLSv1.2"];
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            Array.Fill(first.GetEnabledProtocols(), "modified");
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            first.SetEnabledProtocols(["TLSv1.2", "TLSv1.2"]);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            var third = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Assert.Equal(contextProtocols, third.GetEnabledProtocols());
            }
            finally
            {
                third.Release();
            }
        }
        finally
        {
            first?.Release();
            second?.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2")]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3")]
    public void TestEnablingAnAlreadyDisabledSslProtocol(string cipher, string protocol)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            ciphers: [cipher], protocols: [protocol]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            engine.SetEnabledProtocols([]);
            Assert.Equal(new[] { "SSLv2Hello" }, engine.GetEnabledProtocols());
            engine.SetEnabledProtocols(["TLSv1.2"]);
            var enabled = engine.GetEnabledProtocols();
            Assert.Equal(2, enabled.Length);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, enabled);
        }
        finally
        {
            engine.CloseInbound();
            engine.CloseOutbound();
            engine.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestMaxCertificateListSmallLimitAccept(string protocol, bool referenceCounted)
    {
        CheckMaxCertificateList(protocol, referenceCounted, 1024, 10, false);
    }

    [Theory]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestMaxCertificateListSmallLimitReject(string protocol, bool referenceCounted)
    {
        CheckMaxCertificateList(protocol, referenceCounted, 16 * 1024, 10, true);
    }

    [Theory]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestMaxCertificateListAcceptingLargeLimitAccept(string protocol, bool referenceCounted)
    {
        CheckMaxCertificateList(protocol, referenceCounted, 100 * 1024, 116 * 1024, false);
    }

    [Theory]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestMaxCertificateListAcceptingLargeLimitReject(string protocol, bool referenceCounted)
    {
        CheckMaxCertificateList(protocol, referenceCounted, 100 * 1024, 100 * 1024, true);
    }

    [Theory]
    [InlineData("TLSv1.2", false)]
    [InlineData("TLSv1.2", true)]
    [InlineData("TLSv1.3", false)]
    [InlineData("TLSv1.3", true)]
    public void TestMaxCertificateListAcceptingLargeLimitAcceptWithSessionResumption(string protocol, bool referenceCounted)
    {
        CheckMaxCertificateList(protocol, referenceCounted, 100 * 1024, 116 * 1024, false, true);
    }

    private static void CheckMaxCertificateList(string protocol, bool referenceCounted,
        int extensionSize, int maxCertList, bool reject, bool resume = false)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        Assert.SkipUnless(SslProvider.IsOptionSupported(provider, OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES),
            "Certificate list limits require BoringSSL.");

        X509Bundle certificate = CreateLargeCertificate(extensionSize);
        using var key = (AsymmetricAlgorithm)certificate.GetKeyPair();
        var chain = certificate.GetCertificatePath();
        ReferenceCountedOpenSslContext clientCtx = null;
        ReferenceCountedOpenSslContext serverCtx = null;

        try
        {
            clientCtx = ClientContextWithCertSizeLimit(provider, protocol, key, chain, maxCertList);
            serverCtx = ServerContextWithCertSizeLimit(provider, protocol, key, chain, maxCertList);

            for (int i = 0; i < (resume ? 3 : 1); i++)
            {
                var client = resume
                    ? clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "netty.io", 80)
                    : clientCtx.NewEngine(UnpooledByteBufAllocator.Default);
                ReferenceCountedOpenSslEngine server = null;

                try
                {
                    server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
                    if (reject)
                    {
                        var error = Assert.Throws<AuthenticationException>(() => Handshake(client, server));
                        Assert.Contains("EXCESSIVE_MESSAGE_SIZE", error.Message);
                    }
                    else
                    {
                        Handshake(client, server);
                    }
                }
                finally
                {
                    client.Release();
                    server?.Release();
                }
            }
        }
        finally
        {
            clientCtx?.Release();
            serverCtx?.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    private static ReferenceCountedOpenSslContext ClientContextWithCertSizeLimit(
        SslProvider provider, string protocol, AsymmetricAlgorithm key, X509Certificate2[] chain, int maxCertList)
    {
        return (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .KeyManager(key, chain)
            .SslProvider(provider)
            .Protocols(protocol)
            .EndpointIdentificationAlgorithm(null)
            .Option(OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES, maxCertList)
            .Build();
    }

    private static ReferenceCountedOpenSslContext ServerContextWithCertSizeLimit(
        SslProvider provider, string protocol, AsymmetricAlgorithm key, X509Certificate2[] chain, int maxCertList)
    {
        return (ReferenceCountedOpenSslContext)SslContextBuilder.ForServer(key, chain)
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(provider)
            .Protocols(protocol)
            .Option(OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES, maxCertList)
            .ClientAuth(ClientAuth.REQUIRE)
            .Build();
    }

    private static X509Bundle CreateLargeCertificate(int extensionSize)
    {
        byte[] extension = new byte[extensionSize];
        Random.Shared.NextBytes(extension);
        return new CertificateBuilder()
            .Subject("cn=netty.io")
            .Rsa2048()
            .SetIsCertificateAuthority(true)
            .SetKeyUsage(true, CertificateBuilder.KeyUsage.digitalSignature)
            .AddExtendedKeyUsageClientAuth()
            .AddExtendedKeyUsageServerAuth()
            .AddExtensionOctetString("1.2.840.113635.100.6.2.1", false, extension)
            .BuildSelfSigned();
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestHandshakeWithMultipleCredentials(SSLEngineTestParam param)
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");
        var rsaKey = _certs.RsaKey;
        var rsaCert = _certs.RsaCert;
        var ecdsaKey = _certs.EcdsaKey;
        var ecdsaCert = _certs.EcdsaCert;
        var rsaCredential = OpenSslCredentialBuilder.ForX509(rsaKey, rsaCert).Build();
        IOpenSslCredential ecdsaCredential = null;
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslContext clientContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            ecdsaCredential = OpenSslCredentialBuilder.ForX509(ecdsaKey, ecdsaCert).Build();
            serverContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForServer(rsaKey, rsaCert)
                .SslProvider(SslProvider.OPENSSL_REFCNT)
                .AddCredentials(rsaCredential, ecdsaCredential)
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .Build());
            clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
                .SslProvider(SslProvider.OPENSSL_REFCNT)
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .Build());

            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);
            Assert.True(server.GetSession().IsValid());
        }
        finally
        {
            clientContext?.Release();
            serverContext?.Release();
            client?.Release();
            server?.Release();
            ReferenceCountUtil.SafeRelease(rsaCredential);
            ReferenceCountUtil.SafeRelease(ecdsaCredential);
        }
    }

    [Fact]
    public async Task TestServerSelectsAddedCredentialWithOpenSslProvider()
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");

        // The legacy certificate is RSA. An ECDSA-only client forces OPENSSL to use the added credential.
        var rsaKey = _certs.RsaKey;
        var rsaCert = _certs.RsaCert;
        var ecdsaKey = _certs.EcdsaKey;
        var ecdsaCert = _certs.EcdsaCert;
        var rsaCredential = OpenSslCredentialBuilder.ForX509(rsaKey, rsaCert).Build();
        IOpenSslCredential ecdsaCredential = null;
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslContext clientContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            ecdsaCredential = OpenSslCredentialBuilder.ForX509(ecdsaKey, ecdsaCert).Build();
            serverContext = (ReferenceCountedOpenSslContext)SslContextBuilder.ForServer(rsaKey, rsaCert)
                .SslProvider(SslProvider.OPENSSL)
                .AddCredentials(rsaCredential, ecdsaCredential)
                .Protocols("TLSv1.2")
                .Ciphers(["TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256"])
                .Build();
            clientContext = (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
                .SslProvider(SslProvider.OPENSSL)
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .Protocols("TLSv1.2")
                .Ciphers(["TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256"])
                .Build();

            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            await Handshake(BufferType.Direct, false, client, server, TestContext.Current.CancellationToken);

            using var served = client.GetSession().GetPeerCertificates()[0];
            Assert.Equal("1.2.840.10045.2.1", served.GetKeyAlgorithm()); // id-ecPublicKey
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext?.Release();
            serverContext?.Release();
            ReferenceCountUtil.SafeRelease(rsaCredential);
            ReferenceCountUtil.SafeRelease(ecdsaCredential);
        }
    }

    [Fact]
    public void AddCredentialRetainsAndShutdownReleases()
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");
        var key = _certs.RsaKey;
        var cert = _certs.RsaCert;
        var credential = OpenSslCredentialBuilder.ForX509(key, cert).Build();
        ReferenceCountedOpenSslContext serverContext = null;

        try
        {
            serverContext = (ReferenceCountedOpenSslContext)SslContextBuilder.ForServer(key, cert)
                .SslProvider(SslProvider.OPENSSL_REFCNT)
                .Build();

            var engine = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Assert.Equal(1, credential.RefCnt());
                engine.AddCredential(credential);
                Assert.Equal(2, credential.RefCnt());
                engine.Shutdown();
                Assert.Equal(1, credential.RefCnt());
            }
            finally
            {
                engine.Release();
            }
        }
        finally
        {
            ReferenceCountUtil.SafeRelease(credential);
            serverContext?.Release();
        }
    }

    public static TheoryData<SSLEngineTestParam, bool> NewProviderTestParams()
    {
        var data = new TheoryData<SSLEngineTestParam, bool>();
        foreach (var row in NewTestParams())
        {
            // The Java base test and its reference-counted subclass select different providers.
            data.Add(row.Data, false);
            data.Add(row.Data, true);
        }

        return data;
    }

    private static ReferenceCountedOpenSslContext NewClientContext(SSLEngineTestParam param, SslProvider provider)
    {
        return OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(provider)
            .Protocols(param.Protocols())
            .Ciphers(param.Ciphers())
            .Build());
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestCalculateOutNetBufSizeOverflow(SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var clientContext = NewClientContext(param, provider);
        ReferenceCountedOpenSslEngine client = null;
        try
        {
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            int value = client.CalculateOutNetBufSize(int.MaxValue, 1);
            Assert.True(value > 0);
        }
        finally
        {
            client?.Release();
            clientContext.Release();
        }
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestCalculateOutNetBufSize0(SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var clientContext = NewClientContext(param, provider);
        ReferenceCountedOpenSslEngine client = null;
        try
        {
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            Assert.True(client.CalculateOutNetBufSize(0, 1) > 0);
        }
        finally
        {
            client?.Release();
            clientContext.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUsingX509TrustManagerVerifiesSNIHostname(SSLEngineTestParam param, bool referenceCounted)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        return OpenSslJdkSslEngineInteroptTest.VerifyHostname(param, provider, provider, true,
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUsingX509TrustManagerVerifiesHostname(SSLEngineTestParam param, bool referenceCounted)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        return OpenSslJdkSslEngineInteroptTest.VerifyHostname(param, provider, provider, false,
            TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestSNIMatchersDoesNotThrow(SSLEngineTestParam param, bool referenceCounted)
    {
        WithSniMatcher(param, referenceCounted, [], null);
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestSNIMatchersWithSNINameWithUnderscore(SSLEngineTestParam param, bool referenceCounted)
    {
        WithSniMatcher(param, referenceCounted, "rb8hx3pww30y3tvw0mwy.v1_1"u8.ToArray(),
            engine => Assert.False(engine.CheckSniHostnameMatch("other")));
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestSNIMatchersWithInvalidRequestedSNIName(SSLEngineTestParam param, bool referenceCounted)
    {
        WithSniMatcher(param, referenceCounted, "example.com"u8.ToArray(), engine =>
        {
            Assert.False(engine.CheckSniHostnameMatch("example.com."));
            Assert.False(engine.CheckSniHostnameMatch("example..com"));
            Assert.True(engine.CheckSniHostnameMatch("example.com"));
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SniMatcherControlsServerHandshake(bool accept, bool removeMatcher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var bundle = new CertificateBuilder().Subject("CN=example.com").SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverContext = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key);
        var clientContext = new ReferenceCountedOpenSslClientContext([cert]);
        var server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
        var client = clientContext.NewEngine(UnpooledByteBufAllocator.Default, "example.com", 443);
        try
        {
            string requested = null;
            server.SetSniMatchers(name =>
            {
                requested = name.AsciiName;
                return accept;
            });

            if (removeMatcher)
            {
                SSLContext.SetSniHostnameMatcher(serverContext.Ctx, null);
            }

            if (accept || removeMatcher)
            {
                Handshake(client, server);
            }
            else
            {
                Assert.ThrowsAny<AuthenticationException>(() => Handshake(client, server));
            }

            Assert.Equal(removeMatcher ? null : "example.com", requested);
        }
        finally
        {
            client.Release();
            server.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    private static void WithSniMatcher(SSLEngineTestParam param, bool referenceCounted, byte[] name,
        Action<ReferenceCountedOpenSslEngine> check)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var cert = SSLEngineTest.GetCachedCertificate();
        var context = OpenSslEngineTestParam.WrapContext(param,
            SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                .SslProvider(referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL)
                .Protocols(param.Protocols()).Ciphers(param.Ciphers()).Build());
        ReferenceCountedOpenSslEngine engine = null;
        try
        {
            engine = context.NewEngine(UnpooledByteBufAllocator.Default);
            engine.SetSniMatchers(value => value.GetEncoded().AsSpan().SequenceEqual(name));
            check?.Invoke(engine);
        }
        finally
        {
            engine?.Release();
            context.Release();
        }
    }

    private sealed class DirectBytesCountingAllocator : AbstractByteBufAllocator
    {
        internal long DirectBytes;

        public override bool IsDirectBufferPooled()
        {
            return false;
        }

        protected override ByteBuf NewHeapBuffer(int initialCapacity, int maxCapacity)
        {
            return UnpooledByteBufAllocator.Default.HeapBuffer(initialCapacity, maxCapacity);
        }

        protected override ByteBuf NewDirectBuffer(int initialCapacity, int maxCapacity)
        {
            DirectBytes += initialCapacity;
            return UnpooledByteBufAllocator.Default.DirectBuffer(initialCapacity, maxCapacity);
        }
    }

    private static async Task WithUnwrapEngines(SSLEngineTestParam param, bool referenceCounted, CancellationToken token,
        Action<ReferenceCountedOpenSslEngine, ReferenceCountedOpenSslEngine, DirectBytesCountingAllocator> test,
        bool clientHandler = false, bool serverHandler = true)
    {
        var (clientContext, serverContext) = NewContexts(param, referenceCounted);
        var alloc = new DirectBytesCountingAllocator();
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            client = clientHandler ? clientContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine()
                : clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            server = serverHandler ? serverContext.NewHandler(alloc).OpenSslEngine() : serverContext.NewEngine(alloc);
            await Handshake(param.Type(), param.Delegate(), client, server, token);
            test(client, server, alloc);
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    private static Memory<byte> WrapIntoHeapBuffer(ReferenceCountedOpenSslEngine client, byte[] data, int recordLength)
    {
        int maxOverhead = client.GetSession().GetPacketBufferSize() - MAX_PLAINTEXT_LENGTH;
        var enc = new byte[data.Length / recordLength * (recordLength + maxOverhead)];
        int written = 0;
        for (int offset = 0; offset < data.Length; offset += recordLength)
        {
            var result = client.Wrap(data.AsSpan(offset, recordLength), enc.AsMemory(written));
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(recordLength, result.BytesConsumed());
            written += result.BytesProduced();
        }

        return enc.AsMemory(0, written);
    }

    private static void AssertUnwrap(EngineResult result, Status status, int consumed, int produced)
    {
        Assert.Equal(status, result.GetStatus());
        Assert.Equal(consumed, result.BytesConsumed());
        Assert.Equal(produced, result.BytesProduced());
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapHeapBufferIntoSmallerBufferCopiesEachRecordOnce(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            byte[] data = new byte[4 * MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            var enc = WrapIntoHeapBuffer(client, data, MAX_PLAINTEXT_LENGTH);
            var plain = Unpooled.DirectBuffer(MAX_PLAINTEXT_LENGTH);
            try
            {
                var received = new byte[data.Length];
                alloc.DirectBytes = 0;
                int calls = 0;
                while (!enc.IsEmpty)
                {
                    var dst = plain.AsMemory(0, MAX_PLAINTEXT_LENGTH);
                    var result = server.Unwrap(enc, dst.Span);
                    Assert.Equal(Status.OK, result.GetStatus());
                    Assert.Equal(MAX_PLAINTEXT_LENGTH, result.BytesProduced());
                    dst.Span.CopyTo(received.AsSpan(calls * MAX_PLAINTEXT_LENGTH));
                    enc = enc[result.BytesConsumed()..];
                    calls++;
                }

                Assert.Equal(data, received);
                Assert.True(alloc.DirectBytes <= (long)calls * server.MaxEncryptedPacketLength());
            }
            finally
            {
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapEmptySourceDrainsPendingPlaintext(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            byte[] data = new byte[MAX_PLAINTEXT_LENGTH];
            int chunk = (data.Length - 200) / 2;
            Random.Shared.NextBytes(data);
            var encrypted = WrapFullRecord(param, client, data);
            var plain = AllocateBuffer(param.Type(), chunk);
            var empty = AllocateBuffer(param.Type(), 0);
            try
            {
                var enc = encrypted.AsMemory(encrypted.ReaderIndex(), encrypted.ReadableBytes());
                var received = new byte[data.Length];
                var dst = plain.AsMemory(0, chunk);
                var result = server.Unwrap(enc, dst.Span);
                AssertUnwrap(result, Status.BUFFER_OVERFLOW, enc.Length, chunk);
                enc = enc[result.BytesConsumed()..];
                Assert.True(enc.IsEmpty);
                dst.Span.CopyTo(received);

                AssertUnwrap(server.Unwrap(enc, dst.Span), Status.BUFFER_OVERFLOW, 0, chunk);
                dst.Span.CopyTo(received.AsSpan(chunk));
                result = server.Unwrap([empty.AsMemory(0, 0), enc], 0, 2, [dst], 0, 1);
                AssertUnwrap(result, Status.OK, 0, data.Length - 2 * chunk);
                dst.Span[..result.BytesProduced()].CopyTo(received.AsSpan(2 * chunk));
                Assert.Equal(data, received);
                AssertUnwrap(server.Unwrap(enc, dst.Span), Status.BUFFER_UNDERFLOW, 0, 0);
            }
            finally
            {
                empty.Release();
                encrypted.Release();
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapHeapBuffersCopiedInPartsInOrder(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            byte[] data = new byte[4 * MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            var enc = WrapIntoHeapBuffer(client, data, 256);
            var first = enc[..^512];
            Assert.True(first.Length > data.Length + data.Length / MAX_PLAINTEXT_LENGTH * server.MaxWrapOverhead());
            var plain = Unpooled.DirectBuffer(data.Length);
            try
            {
                var dst = plain.AsMemory(0, data.Length);
                var result = server.Unwrap([first, enc[^512..]], 0, 2, [dst], 0, 1);
                AssertUnwrap(result, Status.OK, enc.Length, data.Length);
                Assert.True(data.AsSpan().SequenceEqual(dst.Span));
            }
            finally
            {
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapHeapBufferIntoBufferThatBufferedPlaintextFillsCopiesNothing(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            byte[] data = new byte[2 * MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            var enc = WrapIntoHeapBuffer(client, data, MAX_PLAINTEXT_LENGTH);
            int firstLength = SslUtils.GetEncryptedPacketLength(new ReadOnlyMemory<byte>[] { enc }, 0);
            var received = new byte[data.Length];
            var plain = Unpooled.DirectBuffer(MAX_PLAINTEXT_LENGTH);
            try
            {
                var dst = plain.AsMemory(0, MAX_PLAINTEXT_LENGTH).Span;
                int half = dst.Length / 2;
                AssertUnwrap(server.Unwrap(enc, dst[..half]), Status.BUFFER_OVERFLOW, firstLength, half);
                dst[..half].CopyTo(received);
                enc = enc[firstLength..];

                alloc.DirectBytes = 0;
                AssertUnwrap(server.Unwrap(enc, dst[..half]), Status.OK, 0, half);
                Assert.Equal(0, alloc.DirectBytes);
                dst[..half].CopyTo(received.AsSpan(half));

                AssertUnwrap(server.Unwrap(enc, dst), Status.OK, enc.Length, MAX_PLAINTEXT_LENGTH);
                dst.CopyTo(received.AsSpan(MAX_PLAINTEXT_LENGTH));
                Assert.Equal(data, received);
            }
            finally
            {
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapRandomRecordsIntoRandomBuffersJDKCompatibilityModeOn(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            for (int seed = 0; seed < 10; seed++)
            {
                UnwrapRandomRecords(param.Type(), seed, client, server);
            }
        }, serverHandler: false);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestUnwrapRandomRecordsIntoRandomBuffersJDKCompatibilityModeOff(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            for (int seed = 0; seed < 10; seed++)
            {
                UnwrapRandomRecords(param.Type(), seed, client, server);
            }
        }, serverHandler: true);
    }

    private static void UnwrapRandomRecords(BufferType type, int seed, ReferenceCountedOpenSslEngine client,
        ReferenceCountedOpenSslEngine server)
    {
        var random = new Random(seed);
        int[] lengths = new int[1 + random.Next(16)];
        int total = 0;
        for (int i = 0; i < lengths.Length; i++)
        {
            lengths[i] = random.Next(4) switch
            {
                0 => 1 + random.Next(64),
                1 => 1 + random.Next(2048),
                2 => MAX_PLAINTEXT_LENGTH,
                _ => 1 + random.Next(MAX_PLAINTEXT_LENGTH)
            };
            total += lengths[i];
        }

        byte[] data = new byte[total];
        random.NextBytes(data);
        byte[] wire = new byte[lengths.Length * client.GetSession().GetPacketBufferSize()];
        int written = 0;
        int offset = 0;
        foreach (int length in lengths)
        {
            var result = client.Wrap(data.AsSpan(offset, length), wire.AsMemory(written));
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(length, result.BytesConsumed());
            written += result.BytesProduced();
            offset += length;
        }

        var received = new byte[total];
        int consumed = 0;
        int produced = 0;
        bool stalled = false;
        for (int call = 0; consumed < written || produced < total; call++)
        {
            string message = $"seed {seed}, call {call}, consumed {consumed}/{written}, received {produced}/{total}";
            Assert.True(call < 10000, message);
            int available = written - consumed;
            int length = stalled || random.Next(2) == 0 ? available : random.Next(available + 1);
            int appSize = server.GetSession().GetApplicationBufferSize();
            var buffers = new List<ByteBuf>();
            try
            {
                var srcs = new List<Memory<byte>>();
                int remaining = length;
                do
                {
                    int part = remaining == 0 || random.Next(8) == 0 ? 0 :
                        random.Next(4) == 0 ? remaining : 1 + random.Next(remaining);
                    var src = NewRandomBuffer(part);
                    wire.AsSpan(consumed + length - remaining, part).CopyTo(src.Span);
                    srcs.Add(src);
                    remaining -= part;
                }
                while (remaining > 0);

                var dsts = new Memory<byte>[1 + random.Next(3)];
                int capacity = 0;
                for (int i = 0; i < dsts.Length; i++)
                {
                    int size = random.Next(5) switch
                    {
                        0 => random.Next(17),
                        1 => 1 + random.Next(2048),
                        2 => MAX_PLAINTEXT_LENGTH - 1 + random.Next(3),
                        3 => MAX_RECORD_SIZE,
                        _ => 1 + random.Next(4 * MAX_PLAINTEXT_LENGTH)
                    };
                    dsts[i] = NewRandomBuffer(size);
                    capacity += size;
                }

                if (stalled && capacity < appSize)
                {
                    capacity += appSize - dsts[^1].Length;
                    dsts[^1] = NewRandomBuffer(appSize);
                }

                bool mustMakeProgress = length == available && capacity >= appSize;
                var result = server.Unwrap(srcs.ToArray(), 0, srcs.Count, dsts, 0, dsts.Length);
                Assert.True(result.GetStatus() is Status.OK or Status.BUFFER_OVERFLOW or Status.BUFFER_UNDERFLOW, message);
                // Memory slices have no mutable position. Bound both counts and reconstruct the output in order.
                Assert.InRange(result.BytesConsumed(), 0, length);
                Assert.InRange(result.BytesProduced(), 0, Math.Min(total - produced, capacity));
                int left = result.BytesProduced();
                foreach (var dst in dsts)
                {
                    int count = Math.Min(dst.Length, left);
                    dst.Span[..count].CopyTo(received.AsSpan(produced));
                    produced += count;
                    left -= count;
                }

                Assert.Equal(0, left);
                consumed += result.BytesConsumed();
                stalled = result.BytesConsumed() == 0 && result.BytesProduced() == 0;
                Assert.True(!stalled || !mustMakeProgress, message);
            }
            finally
            {
                foreach (var buffer in buffers)
                {
                    buffer.Release();
                }
            }

            Memory<byte> NewRandomBuffer(int length)
            {
                int start = random.Next(16);
                bool direct = type == BufferType.Direct || type == BufferType.Mixed && random.Next(2) == 0;
                var buffer = AllocateBuffer(direct ? BufferType.Direct : BufferType.Heap, start + length);
                buffers.Add(buffer);
                return buffer.AsMemory(start, length);
            }
        }

        Assert.True(data.AsSpan().SequenceEqual(received), $"seed {seed}");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestPartialPacketUnwrapJDKCompatabilityModeOff(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            var data = new byte[1536];
            Random.Shared.NextBytes(data);
            var enc = AllocateBuffer(param.Type(), client.GetSession().GetPacketBufferSize());
            var plain = AllocateBuffer(param.Type(), server.GetSession().GetApplicationBufferSize());
            try
            {
                var wire = enc.AsMemory(0, enc.Capacity());
                var first = client.Wrap(data.AsSpan(0, 1024), wire);
                Assert.Equal(Status.OK, first.GetStatus());
                Assert.Equal(1024, first.BytesConsumed());
                var second = client.Wrap(data.AsSpan(1024), wire[first.BytesProduced()..]);
                Assert.Equal(Status.OK, second.GetStatus());
                Assert.Equal(512, second.BytesConsumed());
                wire = wire[..(first.BytesProduced() + second.BytesProduced())];
                int half = first.BytesProduced() / 2;
                int position = 0;
                foreach (int size in new[] { half, wire.Length - half - 1, 1 })
                {
                    var result = server.Unwrap(wire[..size], plain.AsMemory(position, plain.Capacity() - position).Span);
                    Assert.Equal(Status.OK, result.GetStatus());
                    Assert.Equal(size, result.BytesConsumed());
                    position += result.BytesProduced();
                    wire = wire[size..];
                }

                Assert.True(data.AsSpan().SequenceEqual(plain.AsMemory(0, position).Span));
            }
            finally
            {
                enc.Release();
                plain.Release();
            }
        }, clientHandler: true);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestBufferUnderFlowAvoidedIfJDKCompatabilityModeOff(SSLEngineTestParam param, bool referenceCounted)
    {
        return WithUnwrapEngines(param, referenceCounted, TestContext.Current.CancellationToken, (client, server, alloc) =>
        {
            var enc = AllocateBuffer(param.Type(), client.GetSession().GetPacketBufferSize());
            var plain = AllocateBuffer(param.Type(), server.GetSession().GetApplicationBufferSize());
            try
            {
                var wire = enc.AsMemory(0, enc.Capacity());
                var wrapped = client.Wrap(new byte[1024], wire);
                Assert.Equal(Status.OK, wrapped.GetStatus());
                Assert.Equal(1024, wrapped.BytesConsumed());
                int remaining = wrapped.BytesProduced();
                var dst = plain.AsMemory(0, plain.Capacity()).Span;
                int header = SslUtils.SSL_RECORD_HEADER_LENGTH;
                AssertUnwrap(server.Unwrap(wire[..(header - 1)], dst), Status.OK, header - 1, 0);
                AssertUnwrap(server.Unwrap(wire.Slice(header - 1, 1), dst), Status.OK, 1, 0);
                remaining -= header;

                int part = remaining - 1 - header;
                AssertUnwrap(server.Unwrap(wire.Slice(header, part), dst), Status.OK, part, 0);
                remaining -= part;
                // The Java limit drops below the current position, then position is reset to zero.
                AssertUnwrap(server.Unwrap(wire.Slice(remaining, 0), dst), Status.BUFFER_UNDERFLOW, 0, 0);
                AssertUnwrap(server.Unwrap(wire[..remaining], dst), Status.OK, remaining, 0);
            }
            finally
            {
                enc.Release();
                plain.Release();
            }
        }, clientHandler: true);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestExtraDataInLastSrcBufferForClientUnwrapNonjdkCompatabilityMode(bool referenceCounted)
    {
        var param = new SSLEngineTestParam(BufferType.Direct, SSLEngineTest.ProtocolCipherCombo.Tlsv12(), false);
        var (clientContext, serverContext) = NewContexts(param, referenceCounted);
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            client = clientContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
            server = serverContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken,
                extraData: true);
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestNoKeyFound(SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.SupportsKeyManagerFactory(), "OpenSSL key manager factory unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var clientContext = NewClientContext(param, provider);
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((_, _) => null).SslProvider(provider)
                    .Protocols(param.Protocols()).Ciphers(param.Ciphers()).Build());
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            await Assert.ThrowsAnyAsync<AuthenticationException>(() =>
                Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken));
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestAlertNotLostWhenHandshakeFailsAfterTask(SSLEngineTestParam param, bool referenceCounted)
    {
        TestAlertNotLostWhenHandshakeFailsAfterTask0(param, referenceCounted, false);
    }

    [Theory]
    [MemberData(nameof(NewProviderTestParams))]
    public void TestAlertNotLostWhenHandshakeFailsAfterTaskEmptyDst(SSLEngineTestParam param, bool referenceCounted)
    {
        TestAlertNotLostWhenHandshakeFailsAfterTask0(param, referenceCounted, true);
    }

    private sealed class InvalidSignatureMethod : IOpenSslPrivateKeyMethod
    {
        public byte[] Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input)
        {
            var signature = new byte[256];
            Random.Shared.NextBytes(signature);
            return signature;
        }

        public byte[] Decrypt(IOpenSslEngine engine, byte[] input)
        {
            throw new NotSupportedException();
        }
    }

    private static void TestAlertNotLostWhenHandshakeFailsAfterTask0(SSLEngineTestParam param,
        bool referenceCounted, bool emptyDstFirst)
    {
        Assert.SkipUnless(OpenSsl.IsBoringSSL() && param is OpenSslEngineTestParam { UseTasks: true }
            && param.Combo() == SSLEngineTest.ProtocolCipherCombo.Tlsv13(),
            "Requires delegated certificate verification and TLS 1.3.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        using var factory = OpenSslX509KeyManagerFactory.NewKeyless(cert.GetCertificate());
        var clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .KeyManager(factory).Option(OpenSslContextOption.PRIVATE_KEY_METHOD, new InvalidSignatureMethod())
            .TrustManager(InsecureTrustManagerFactory.INSTANCE).SslProvider(provider)
            .Protocols(param.Protocols()).Ciphers(param.Ciphers()).Build());
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        var buffers = new List<ByteBuf>();
        try
        {
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .TrustManager(InsecureTrustManagerFactory.INSTANCE).ClientAuth(ClientAuth.REQUIRE)
                    .SslProvider(provider).Protocols(param.Protocols()).Ciphers(param.Ciphers()).Build());
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            var cToS = Allocate(client.GetSession().GetPacketBufferSize());
            var sToC = Allocate(server.GetSession().GetPacketBufferSize());
            var clientApp = Allocate(client.GetSession().GetApplicationBufferSize());
            var serverApp = Allocate(server.GetSession().GetApplicationBufferSize());
            client.BeginHandshake();
            server.BeginHandshake();
            bool clientFinished = false;
            bool taskRunAfterClientFinished = false;
            for (int i = 0; i < 16 && !taskRunAfterClientFinished; i++)
            {
                clientFinished |= WrapAll(client, cToS, out int sent);
                var input = cToS[..sent];
                while (!input.IsEmpty)
                {
                    var result = server.Unwrap(input, serverApp.Span);
                    input = input[result.BytesConsumed()..];
                    if (result.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
                    {
                        RunTasks(server);
                        if (clientFinished)
                        {
                            taskRunAfterClientFinished = true;
                            break;
                        }
                    }
                    else if (result.BytesConsumed() == 0)
                    {
                        break;
                    }
                }

                if (taskRunAfterClientFinished)
                {
                    break;
                }

                WrapAll(server, sToC, out sent);
                input = sToC[..sent];
                while (!input.IsEmpty)
                {
                    var result = client.Unwrap(input, clientApp.Span);
                    input = input[result.BytesConsumed()..];
                    if (result.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
                    {
                        RunTasks(client);
                    }
                    else if (result.BytesConsumed() == 0)
                    {
                        break;
                    }
                }
            }

            Assert.True(taskRunAfterClientFinished);
            if (emptyDstFirst)
            {
                var result = server.Wrap([], Memory<byte>.Empty);
                AssertUnwrap(result, Status.BUFFER_OVERFLOW, 0, 0);
                Assert.Equal(HandshakeStatus.NEED_WRAP, result.GetHandshakeStatus());
            }

            Assert.Equal(HandshakeStatus.NEED_WRAP, server.GetHandshakeStatus());
            var alert = server.Wrap([], sToC);
            Assert.Equal(HandshakeStatus.NEED_WRAP, alert.GetHandshakeStatus());
            Assert.InRange(alert.BytesProduced(), 1, sToC.Length);
            Assert.ThrowsAny<AuthenticationException>(() => server.Wrap([], sToC[alert.BytesProduced()..]));
            var cause = Assert.ThrowsAny<AuthenticationException>(() =>
            {
                var input = sToC[..alert.BytesProduced()];
                while (!input.IsEmpty)
                {
                    int consumed = client.Unwrap(input, clientApp.Span).BytesConsumed();
                    if (consumed == 0)
                    {
                        break;
                    }

                    input = input[consumed..];
                }
            });
            Assert.Contains("ALERT", cause.Message);
        }
        finally
        {
            foreach (var buffer in buffers)
            {
                buffer.Release();
            }

            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }

        Memory<byte> Allocate(int size)
        {
            var buffer = AllocateBuffer(param.Type(), size);
            buffers.Add(buffer);
            return buffer.AsMemory(0, size);
        }
    }

    private static bool WrapAll(ReferenceCountedOpenSslEngine engine, Memory<byte> dst, out int written)
    {
        bool finished = false;
        written = 0;
        for (;;)
        {
            var result = engine.Wrap([], dst[written..]);
            written += result.BytesProduced();
            finished |= result.GetHandshakeStatus() == HandshakeStatus.FINISHED;
            if (result.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
            {
                RunTasks(engine);
            }
            else if (result.BytesProduced() == 0)
            {
                return finished;
            }
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestSessionCache(SSLEngineTestParam param, bool referenceCounted)
    {
        var token = TestContext.Current.CancellationToken;
        return WithSessionContexts(param, referenceCounted, async (client, server) =>
        {
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "a.netty.io", 9999, false);
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "a.netty.io", 9999, true);
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "b.netty.io", 9999, false);
            InvalidateSessionsAndAssert(server.SessionContext());
            InvalidateSessionsAndAssert(client.SessionContext());
            AssertSessionContext(client.SessionContext());
            AssertSessionContext(server.SessionContext());
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestSessionCacheSize(SSLEngineTestParam param, bool referenceCounted)
    {
        var token = TestContext.Current.CancellationToken;
        return WithSessionContexts(param, referenceCounted, async (client, server) =>
        {
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "a.netty.io", 9999, false);
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "b.netty.io", 9999, false);
            await DoHandshakeVerifyReusedAndClose(param, client, server, token, "b.netty.io", 9999, true);
        }, clientCacheSize: 1);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSessionCacheTimeout(bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsSessionCacheSupported(), "Requires session cache support.");
        var token = TestContext.Current.CancellationToken;
        // Overlap the 1500 ms waits. Each combination owns both contexts and their caches.
        var tasks = new List<Task>();
        foreach (var row in NewTestParams())
        {
            var param = row.Data;
            tasks.Add(WithSessionContexts(param, referenceCounted, async (client, server) =>
            {
                await DoHandshakeVerifyReusedAndClose(param, client, server, token, "a.netty.io", 9999, false);
                await Task.Delay(1500, token);
                AssertSessionCache(server.SessionContext(), 0);
                AssertSessionCache(client.SessionContext(), 0);
            }, timeout: 1));
        }

        await Task.WhenAll(tasks);
    }

    private static async Task WithSessionContexts(SSLEngineTestParam param, bool referenceCounted,
        Func<ReferenceCountedOpenSslContext, ReferenceCountedOpenSslContext, Task> test,
        int timeout = 0, int clientCacheSize = 0)
    {
        Assert.SkipUnless(OpenSsl.IsSessionCacheSupported(), "Requires session cache support.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        var client = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE).SslProvider(provider)
            .Protocols(param.Protocols()).Ciphers(param.Ciphers())
            .SessionTimeout(timeout).SessionCacheSize(clientCacheSize).Build());
        ReferenceCountedOpenSslContext server = null;
        try
        {
            server = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(provider).Protocols(param.Protocols()).Ciphers(param.Ciphers())
                    .SessionTimeout(timeout).Build());
            await test(client, server);
        }
        finally
        {
            client.Release();
            server?.Release();
        }
    }

    private static void AssertSessionContext(OpenSslSessionContext context)
    {
        Assert.True(context.IsSessionCacheEnabled());
        if (context.GetIds().Count > 0)
        {
            context.SetSessionCacheEnabled(false);
            Assert.Empty(context.GetIds());
            Assert.False(context.IsSessionCacheEnabled());
        }
    }

    private static void InvalidateSessionsAndAssert(OpenSslSessionContext context)
    {
        foreach (var id in context.GetIds())
        {
            var session = context.GetSession(id.CloneBytes());
            if (session != null)
            {
                session.Invalidate();
                Assert.False(session.IsValid());
                Assert.Null(context.GetSession(id.CloneBytes()));
            }
        }
    }

    private static void AssertSessionCache(OpenSslSessionContext context, int expected)
    {
        var ids = context.GetIds();
        foreach (var id in ids)
        {
            byte[] bytes = id.CloneBytes();
            Assert.NotEmpty(bytes);
            Assert.Equal(bytes, context.GetSession(bytes).Id.CloneBytes());
        }

        Assert.Equal(expected, ids.Count);
    }

    private static async Task DoHandshakeVerifyReusedAndClose(SSLEngineTestParam param,
        ReferenceCountedOpenSslContext clientContext, ReferenceCountedOpenSslContext serverContext,
        CancellationToken token, string host, int port, bool reuse)
    {
        var client = clientContext.NewEngine(UnpooledByteBufAllocator.Default, host, port);
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            await Handshake(param.Type(), param.Delegate(), client, server, token);
            int clientSessions = clientContext.SessionContext().GetIds().Count;
            int serverSessions = serverContext.SessionContext().GetIds().Count;
            bool clientSessionReused = false;
            if (param.Combo() == SSLEngineTest.ProtocolCipherCombo.Tlsv13())
            {
                var packet = AllocateBuffer(param.Type(), 32 * 1024);
                var app = AllocateBuffer(param.Type(), 32 * 1024);
                try
                {
                    do
                    {
                        Transfer(server, client);
                        Transfer(client, server);
                        clientSessionReused = client.IsSessionReused();
                    } while (reuse ? !clientSessionReused || !server.IsSessionReused()
                        : clientContext.SessionContext().GetIds().Count < clientSessions ||
                          serverContext.SessionContext().GetIds().Count < serverSessions);
                }
                finally
                {
                    packet.Release();
                    app.Release();
                }

                void Transfer(ReferenceCountedOpenSslEngine sender, ReferenceCountedOpenSslEngine receiver)
                {
                    var output = packet.AsMemory(0, 32 * 1024);
                    var plain = app.AsMemory(0, 32 * 1024);
                    var input = plain[..4];
                    int written = 0;
                    EngineResult result;
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        result = sender.Wrap(input.Span, output[written..]);
                        input = input[result.BytesConsumed()..];
                        written += result.BytesProduced();
                    } while (!input.IsEmpty || result.BytesProduced() > 0);

                    input = output[..written];
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        result = receiver.Unwrap(input, plain.Span);
                        input = input[result.BytesConsumed()..];
                        plain = plain[result.BytesProduced()..];
                    } while (!input.IsEmpty || result.BytesProduced() > 0);
                }
            }

            Assert.Equal(reuse, client.IsSessionReused());
            Assert.Equal(reuse, server.IsSessionReused());
            if (reuse)
            {
                if (clientSessionReused)
                {
                    Assert.Equal(true, client.GetSession().GetValue("key"));
                    Assert.True(client.GetSession().GetLastAccessedTime() > client.GetSession().GetCreationTime());
                }
            }
            else
            {
                // Session times have millisecond precision.
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                do
                {
                    await Task.Delay(1, token);
                } while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() == now);

                client.GetSession().PutValue("key", true);
            }

            CloseOutboundAndInbound(param.Type(), client, server, token);
        }
        finally
        {
            client.Release();
            server?.Release();
        }
    }

    private static void CloseOutboundAndInbound(BufferType type, ReferenceCountedOpenSslEngine client,
        ReferenceCountedOpenSslEngine server, CancellationToken token)
    {
        Assert.False(client.IsInboundDone());
        Assert.False(client.IsOutboundDone());
        Assert.False(server.IsInboundDone());
        Assert.False(server.IsOutboundDone());
        Close(client, server);
        Close(server, client);
        client.CloseInbound();
        server.CloseInbound();

        void Close(ReferenceCountedOpenSslEngine sender, ReferenceCountedOpenSslEngine receiver)
        {
            int packetSize = sender.GetSession().GetPacketBufferSize() * 4;
            int appSize = receiver.GetSession().GetApplicationBufferSize() * 4;
            var packet = AllocateBuffer(type, packetSize);
            var app = AllocateBuffer(type, appSize);
            try
            {
                var output = packet.AsMemory(0, packetSize);
                int written = 0;
                sender.CloseOutbound();
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    var result = sender.Wrap([], output[written..]);
                    written += result.BytesProduced();
                    if (result.GetStatus() == Status.CLOSED && result.BytesProduced() == 0)
                    {
                        break;
                    }

                    Assert.True(written < output.Length);
                }

                var input = output[..written];
                var plain = app.AsMemory(0, appSize);
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    var result = receiver.Unwrap(input, plain.Span);
                    input = input[result.BytesConsumed()..];
                    plain = plain[result.BytesProduced()..];
                    if (result.GetStatus() == Status.CLOSED && result.BytesProduced() == 0)
                    {
                        break;
                    }

                    Assert.False(plain.IsEmpty);
                }
            }
            finally
            {
                packet.Release();
                app.Release();
            }
        }
    }

    [Fact(Timeout = 30000)]
    public async Task LeakedEngineIsReclaimedWhileContextAlive()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        // Only OPENSSL has an engine finalizer. Keep its parent alive throughout collection.
        var ctx = (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE).SslProvider(SslProvider.OPENSSL).Build();
        try
        {
            LeakEngine(ctx);
            while (ctx.RefCnt() != 1)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Equal(1, ctx.RefCnt());
        }
        finally
        {
            ctx.Release();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeakEngine(ReferenceCountedOpenSslContext ctx)
    {
        var engine = ctx.NewEngine(UnpooledByteBufAllocator.Default);
        Assert.Equal(2, ctx.RefCnt());
        GC.KeepAlive(engine);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestDefaultTLS1NotAcceptedByDefaultServer(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestDefaultTLS1NotAcceptedByDefault(param, referenceCounted, null, "TLSv1",
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestDefaultTLS11NotAcceptedByDefaultServer(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestDefaultTLS1NotAcceptedByDefault(param, referenceCounted, null, "TLSv1.1",
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestDefaultTLS1NotAcceptedByDefaultClient(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestDefaultTLS1NotAcceptedByDefault(param, referenceCounted, "TLSv1", null,
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestDefaultTLS11NotAcceptedByDefaultClient(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestDefaultTLS1NotAcceptedByDefault(param, referenceCounted, "TLSv1.1", null,
            TestContext.Current.CancellationToken);
    }

    private static async Task TestDefaultTLS1NotAcceptedByDefault(SSLEngineTestParam param, bool referenceCounted,
        string clientProtocol, string serverProtocol, CancellationToken token)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var clientBuilder = SslContextBuilder.ForClient().TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(provider);
        if (clientProtocol != null)
        {
            clientBuilder.Protocols(clientProtocol);
        }

        var cert = SSLEngineTest.GetCachedCertificate();
        var serverBuilder = SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
            .SslProvider(provider);
        if (serverProtocol != null)
        {
            serverBuilder.Protocols(serverProtocol);
        }

        var clientContext = OpenSslEngineTestParam.WrapContext(param, clientBuilder.Build());
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            serverContext = OpenSslEngineTestParam.WrapContext(param, serverBuilder.Build());
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            await Assert.ThrowsAnyAsync<AuthenticationException>(
                () => Handshake(param.Type(), param.Delegate(), client, server, token));
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public void TestExtractMasterkeyWorksCorrectly(SSLEngineTestParam param)
    {
        if (param.Combo() != SSLEngineTest.ProtocolCipherCombo.Tlsv12())
        {
            return;
        }

        var (client, server, clientContext, serverContext) = NewJdkCompatibilityModeEngines(param, false);
        const string enabledCipher = "TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256";
        try
        {
            Assert.SkipUnless(Array.IndexOf(client.GetSupportedCipherSuites(), enabledCipher) >= 0,
                "The Diffie-Hellman cipher is not supported on this runtime.");
            client.SetEnabledCipherSuites([enabledCipher]);
            server.SetEnabledCipherSuites([enabledCipher]);
            int appBufferMax = client.GetSession().GetApplicationBufferSize();
            int netBufferMax = client.GetSession().GetPacketBufferSize();
            var clientIn = new byte[appBufferMax + 50];
            var serverIn = new byte[appBufferMax + 50];
            var cToS = new byte[netBufferMax];
            var sToC = new byte[netBufferMax];
            ReadOnlySpan<byte> clientOut = "Hi Server, I'm Client"u8;
            ReadOnlySpan<byte> serverOut = "Hello Client, I'm Server"u8;
            int clientSent = 0, serverSent = 0, clientReceived = 0, serverReceived = 0;
            int clientBytes = 0, serverBytes = 0;
            bool asserted = false;
            for (int i = 0; i < 1000; i++)
            {
                var cw = client.Wrap(clientOut[clientSent..], cToS.AsMemory(clientBytes));
                var sw = server.Wrap(serverOut[serverSent..], sToC.AsMemory(serverBytes));
                clientSent += cw.BytesConsumed();
                serverSent += sw.BytesConsumed();
                clientBytes += cw.BytesProduced();
                serverBytes += sw.BytesProduced();
                RunTasks(client);
                RunTasks(server);

                var cu = client.Unwrap(sToC.AsMemory(0, serverBytes), clientIn.AsSpan(clientReceived));
                var su = server.Unwrap(cToS.AsMemory(0, clientBytes), serverIn.AsSpan(serverReceived));
                clientReceived += cu.BytesProduced();
                serverReceived += su.BytesProduced();
                RunTasks(client);
                RunTasks(server);
                if (serverReceived == clientOut.Length && clientReceived == serverOut.Length)
                {
                    var serverSsl = serverContext.Ctx.State.Engines.Get(server.SslPointer());
                    var clientSsl = clientContext.Ctx.State.Engines.Get(client.SslPointer());
                    byte[] serverRandom = SSL.GetServerRandom(serverSsl);
                    byte[] clientRandom = SSL.GetClientRandom(clientSsl);
                    byte[] serverKey = SSL.GetMasterKey(serverSsl);
                    byte[] clientKey = SSL.GetMasterKey(clientSsl);
                    byte[] block = null;
                    try
                    {
                        Assert.NotNull(serverKey);
                        Assert.NotNull(clientKey);
                        Assert.True(CryptographicOperations.FixedTimeEquals(serverKey, clientKey));
                        // RFC 5246 section 6.3 places both SHA-256 MAC keys before the AES keys.
                        const int macSize = 32;
                        const int keySize = 16;
                        block = PseudoRandomFunction.Hash(serverKey, "key expansion"u8.ToArray(),
                            [.. serverRandom, .. clientRandom], 2 * (macSize + keySize), "HmacSha256");
                        using var aes = Aes.Create();
                        aes.SetKey(block.AsSpan(2 * macSize, keySize));
                        var payload = cToS.AsSpan(5, su.BytesConsumed() - 5);
                        byte[] plain = aes.DecryptCbc(payload[keySize..], payload[..keySize], PaddingMode.None);
                        Assert.True(plain.AsSpan().StartsWith(clientOut));
                        asserted = true;
                        break;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(serverKey);
                        CryptographicOperations.ZeroMemory(clientKey);
                        CryptographicOperations.ZeroMemory(block);
                    }
                }

                clientBytes -= su.BytesConsumed();
                serverBytes -= cu.BytesConsumed();
                cToS.AsSpan(su.BytesConsumed(), clientBytes).CopyTo(cToS);
                sToC.AsSpan(cu.BytesConsumed(), serverBytes).CopyTo(sToC);
            }

            Assert.True(asserted, "The assertions were never executed.");
        }
        finally
        {
            client.Release();
            server.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    [Theory(Timeout = 120000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestWrapWithDifferentSizesTLSv1(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestWrapWithDifferentSizes(param, referenceCounted, "TLSv1",
        [
            "AES128-SHA", "ECDHE-RSA-AES128-SHA", "DES-CBC3-SHA", "AECDH-DES-CBC3-SHA",
            "CAMELLIA128-SHA", "SEED-SHA", "RC4-MD5", "AES256-SHA",
            "ADH-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA", "ADH-RC4-MD5", "IDEA-CBC-SHA",
            "RC4-SHA", "CAMELLIA256-SHA", "AECDH-RC4-SHA", "ECDHE-RSA-DES-CBC3-SHA",
            "ECDHE-RSA-AES256-SHA", "ECDHE-RSA-RC4-SHA"
        ], TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 120000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestWrapWithDifferentSizesTLSv1_1(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestWrapWithDifferentSizes(param, referenceCounted, "TLSv1.1",
        [
            "ECDHE-RSA-AES256-SHA", "AES256-SHA", "CAMELLIA256-SHA", "ECDHE-RSA-AES256-SHA",
            "SEED-SHA", "CAMELLIA128-SHA", "IDEA-CBC-SHA", "AECDH-RC4-SHA",
            "ADH-RC4-MD5", "RC4-SHA", "ECDHE-RSA-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA",
            "AECDH-DES-CBC3-SHA", "ADH-DES-CBC3-SHA", "DES-CBC3-SHA"
        ], TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 120000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestWrapWithDifferentSizesTLSv1_2(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestWrapWithDifferentSizes(param, referenceCounted, "TLSv1.2",
        [
            "AES128-SHA", "ECDHE-RSA-AES128-SHA", "DES-CBC3-SHA", "AES128-GCM-SHA256",
            "ECDHE-RSA-AES256-SHA384", "AECDH-DES-CBC3-SHA", "AES256-GCM-SHA384", "AES256-SHA256",
            "ECDHE-RSA-AES128-GCM-SHA256", "ECDHE-RSA-AES128-SHA256", "CAMELLIA128-SHA", "SEED-SHA",
            "RC4-MD5", "AES256-SHA", "ADH-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA",
            "ADH-RC4-MD5", "RC4-SHA", "CAMELLIA256-SHA", "AES128-SHA256",
            "AECDH-RC4-SHA", "ECDHE-RSA-DES-CBC3-SHA", "ECDHE-RSA-AES256-GCM-SHA384", "ECDHE-RSA-AES256-SHA",
            "ECDHE-RSA-RC4-SHA"
        ], TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 120000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestWrapWithDifferentSizesSSLv3(SSLEngineTestParam param, bool referenceCounted)
    {
        return TestWrapWithDifferentSizes(param, referenceCounted, "SSLv3",
        [
            "ADH-AES128-SHA", "ADH-CAMELLIA128-SHA", "AECDH-AES128-SHA", "AECDH-DES-CBC3-SHA",
            "CAMELLIA128-SHA", "DHE-RSA-AES256-SHA", "SEED-SHA", "RC4-MD5",
            "ADH-AES256-SHA", "ADH-SEED-SHA", "ADH-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA",
            "ADH-RC4-MD5", "IDEA-CBC-SHA", "DHE-RSA-AES128-SHA", "RC4-SHA",
            "CAMELLIA256-SHA", "AECDH-RC4-SHA", "DHE-RSA-SEED-SHA", "AECDH-AES256-SHA",
            "ECDHE-RSA-DES-CBC3-SHA", "ADH-CAMELLIA256-SHA", "DHE-RSA-CAMELLIA256-SHA", "DHE-RSA-CAMELLIA128-SHA",
            "ECDHE-RSA-RC4-SHA"
        ], TestContext.Current.CancellationToken);
    }

    private static async Task TestWrapWithDifferentSizes(SSLEngineTestParam param, bool referenceCounted,
        string protocol, string[] ciphers, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable() && OpenSsl.IsProtocolSupported(protocol), protocol + " unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        var clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(cert.GetCertificate()).EndpointIdentificationAlgorithm(null).SslProvider(provider).Build());
        ReferenceCountedOpenSslContext serverContext = null;
        try
        {
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(provider).Option(OpenSslContextOption.TMP_DH_KEYLENGTH, 2048).Build());
            foreach (string cipher in ciphers)
            {
                if (!OpenSsl.IsCipherSuiteAvailable(cipher))
                {
                    continue;
                }

                var client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
                ReferenceCountedOpenSslEngine server = null;
                try
                {
                    server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
                    client.SetEnabledCipherSuites([cipher]);
                    client.SetEnabledProtocols([protocol]);
                    server.SetEnabledCipherSuites([cipher]);
                    server.SetEnabledProtocols([protocol]);
                    try
                    {
                        await Handshake(param.Type(), param.Delegate(), client, server, cancellationToken);
                    }
                    catch (AuthenticationException ex) when (ex.Message.Contains("unsupported protocol")
                        || ex.Message.Contains("no protocols available"))
                    {
                        Assert.Skip(protocol + " not supported with cipher " + cipher);
                    }

                    for (int length = 64; length < MAX_PLAINTEXT_LENGTH; length += 64)
                    {
                        TestWrapDstBigEnough(param.Type(), client, length);
                    }

                    TestWrapDstBigEnough(param.Type(), client, MAX_PLAINTEXT_LENGTH);
                }
                finally
                {
                    client.Release();
                    server?.Release();
                }
            }
        }
        finally
        {
            clientContext.Release();
            serverContext?.Release();
        }
    }

    private static void TestWrapDstBigEnough(BufferType type, ReferenceCountedOpenSslEngine engine, int srcLen)
    {
        var src = AllocateBuffer(type, srcLen).WriteZero(srcLen);
        var dst = AllocateBuffer(type, srcLen + engine.MaxWrapOverhead());
        try
        {
            var result = engine.Wrap(src.ReadableMemory.Span, dst.AsMemory(0, dst.Capacity()));
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(srcLen, result.BytesConsumed());
            Assert.True(result.BytesProduced() > result.BytesConsumed());
            src.SkipBytes(result.BytesConsumed());
            dst.WriterIndex(result.BytesProduced());
            Assert.Equal(result.BytesProduced(), dst.ReadableBytes());
            Assert.False(src.IsReadable());
        }
        finally
        {
            src.Release();
            dst.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestOnlySmallBufferNeededForWrap(SSLEngineTestParam param, bool referenceCounted)
    {
        await WithClientEngine(param, referenceCounted, TestContext.Current.CancellationToken, client =>
        {
            // Mark the entire source buffer readable as with a newly allocated ByteBuffer.
            const int srcLen = 1024;
            var src = AllocateBuffer(param.Type(), srcLen).WriteZero(srcLen);
            int capacity = src.Capacity() + client.MaxWrapOverhead();
            var dstTooSmall = AllocateBuffer(param.Type(), capacity - 1);
            var dst = AllocateBuffer(param.Type(), capacity);
            try
            {
                // One byte below the required capacity must leave the input untouched.
                var result = client.Wrap(src.ReadableMemory.Span, dstTooSmall.AsMemory(0, dstTooSmall.Capacity()));
                Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                Assert.Equal(src.Capacity(), src.ReadableBytes());
                Assert.Equal(dst.Capacity(), dst.WritableBytes());

                // The plaintext length plus the maximum record overhead is sufficient.
                result = client.Wrap(src.ReadableMemory.Span, dst.AsMemory(0, dst.Capacity()));
                src.SkipBytes(result.BytesConsumed());
                dst.WriterIndex(result.BytesProduced());
                Assert.Equal(Status.OK, result.GetStatus());
                Assert.Equal(srcLen, result.BytesConsumed());
                Assert.Equal(0, src.ReadableBytes());
                Assert.True(result.BytesProduced() > srcLen);
                Assert.Equal(src.Capacity() - result.BytesConsumed(), src.ReadableBytes());
                Assert.Equal(dst.Capacity() - result.BytesProduced(), dst.WritableBytes());
            }
            finally
            {
                src.Release();
                dstTooSmall.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestNeededDstCapacityIsCorrectlyCalculated(SSLEngineTestParam param, bool referenceCounted)
    {
        await WithClientEngine(param, referenceCounted, TestContext.Current.CancellationToken, client =>
        {
            var src = AllocateBuffer(param.Type(), 1024).WriteZero(1024);
            var src2 = src.Duplicate();
            var dst = AllocateBuffer(param.Type(), src.Capacity() + client.MaxWrapOverhead());
            try
            {
                ReadOnlyMemory<byte>[] srcs = [src.ReadableMemory, src2.ReadableMemory];
                var result = client.Wrap(srcs, 0, srcs.Length, dst.AsMemory(0, dst.Capacity()));
                Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, src.ReaderIndex());
                Assert.Equal(0, src2.ReaderIndex());
                Assert.Equal(0, dst.WriterIndex());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
            }
            finally
            {
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestSrcsLenOverFlowCorrectlyHandled(SSLEngineTestParam param, bool referenceCounted)
    {
        await WithClientEngine(param, referenceCounted, TestContext.Current.CancellationToken, client =>
        {
            var src = AllocateBuffer(param.Type(), 1024).WriteZero(1024);
            var dst = AllocateBuffer(param.Type(), client.MaxEncryptedPacketLength() - 1);
            const long maxLen = (long)int.MaxValue * 2;
            int count = (int)((maxLen + src.Capacity() - 1) / src.Capacity());
            var srcs = ArrayPool<ReadOnlyMemory<byte>>.Shared.Rent(count);
            try
            {
                // Each copy is a separate view of the same bytes, like ByteBuffer.duplicate().
                ReadOnlyMemory<byte> view = src.ReadableMemory;
                Array.Fill(srcs, view, 0, count);
                var result = client.Wrap(srcs, 0, count, dst.AsMemory(0, dst.Capacity()));
                Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());

                // Memory has no mutable position. Verify every view retains its original range.
                Assert.Equal(-1, srcs.AsSpan(0, count).IndexOfAnyExcept(view));
                Assert.Equal(0, dst.WriterIndex());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
            }
            finally
            {
                ArrayPool<ReadOnlyMemory<byte>>.Shared.Return(srcs, clearArray: true);
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestCorrectlyCalculateSpaceForAlert(SSLEngineTestParam param, bool referenceCounted)
    {
        return CheckSpaceForAlert(param, referenceCounted, true, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestCorrectlyCalculateSpaceForAlertJDKCompatabilityModeOff(SSLEngineTestParam param, bool referenceCounted)
    {
        return CheckSpaceForAlert(param, referenceCounted, false, TestContext.Current.CancellationToken);
    }

    private static Task CheckSpaceForAlert(SSLEngineTestParam param, bool referenceCounted,
        bool jdkCompatibilityMode, CancellationToken cancellationToken)
    {
        return WithClientEngine(param, referenceCounted, cancellationToken, client =>
        {
            // Closing the outbound side should produce an alert.
            client.CloseOutbound();
            var empty = AllocateBuffer(param.Type(), 0);
            var dst = AllocateBuffer(param.Type(), client.GetSession().GetPacketBufferSize());
            try
            {
                // One byte cannot hold an SSL record.
                var result = client.Wrap(empty.ReadableMemory.Span, dst.AsMemory(0, 1));
                Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());

                // Restore the full limit and verify that the alert fills exactly one record.
                dst.WriterIndex(result.BytesProduced());
                result = client.Wrap(empty.ReadableMemory.Span, dst.AsMemory(dst.WriterIndex(), dst.WritableBytes()));
                Assert.Equal(Status.CLOSED, result.GetStatus());
                dst.WriterIndex(dst.WriterIndex() + result.BytesProduced());

                int length = SslUtils.GetEncryptedPacketLength(new[] { dst.ReadableMemory }, 0);
                Assert.Equal(length, dst.ReadableBytes());
            }
            finally
            {
                empty.Release();
                dst.Release();
            }
        }, jdkCompatibilityMode);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestMultipleRecordsInOneBufferWithNonZeroPositionJDKCompatabilityModeOff(
        SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        var clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(cert.GetCertificate())
            .SslProvider(provider)
            .Protocols(param.Protocols())
            .Ciphers(param.Ciphers())
            .EndpointIdentificationAlgorithm(null)
            .Build());
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        ByteBuf plainClientOut = null;
        ByteBuf plainServerOut = null;
        ByteBuf encClientToServer = null;
        ByteBuf combined = null;
        try
        {
            client = clientContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(provider)
                    .Protocols(param.Protocols())
                    .Ciphers(param.Ciphers())
                    .Build());
            server = serverContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();

            // Keep both records below the maximum encrypted packet length.
            const int plainClientOutLen = 1024;
            plainClientOut = AllocateBuffer(param.Type(), plainClientOutLen).WriteZero(plainClientOutLen);
            plainServerOut = AllocateBuffer(param.Type(), server.GetSession().GetApplicationBufferSize());
            encClientToServer = AllocateBuffer(param.Type(), client.GetSession().GetPacketBufferSize());

            const int positionOffset = 1;
            combined = AllocateBuffer(param.Type(), encClientToServer.Capacity() * 2 + positionOffset);
            combined.WriterIndex(positionOffset);

            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);

            for (int i = 0; i < 2; i++)
            {
                var result = client.Wrap(plainClientOut.ReadableMemory.Span,
                    encClientToServer.AsMemory(0, encClientToServer.Capacity()));
                Assert.Equal(plainClientOut.Capacity(), result.BytesConsumed());
                Assert.True(result.BytesProduced() > 0);

                encClientToServer.WriterIndex(result.BytesProduced());
                combined.WriteBytes(encClientToServer);
                encClientToServer.Clear();
            }

            // Start after the prefix and leave the last byte of the second record out of this unwrap.
            combined.SetIndex(positionOffset, combined.WriterIndex() - positionOffset);
            int combinedLength = combined.ReadableBytes();
            var unwrapped = server.Unwrap(combined.AsMemory(combined.ReaderIndex(), combinedLength),
                plainServerOut.AsMemory(0, plainServerOut.Capacity()).Span);
            combined.SkipBytes(unwrapped.BytesConsumed());
            Assert.Equal(0, combined.ReadableBytes());
            Assert.Equal(combinedLength, unwrapped.BytesConsumed());
            Assert.Equal(plainClientOutLen, unwrapped.BytesProduced());
        }
        finally
        {
            combined?.Release();
            encClientToServer?.Release();
            plainServerOut?.Release();
            plainClientOut?.Release();
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestInputTooBigAndFillsUpBuffersJDKCompatabilityModeOff(
        SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        var clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(cert.GetCertificate())
            .SslProvider(provider)
            .Protocols(param.Protocols())
            .Ciphers(param.Ciphers())
            .EndpointIdentificationAlgorithm(null)
            .Build());
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        ByteBuf plainClient = null;
        ByteBuf plainClient2 = null;
        ByteBuf plainClientTotal = null;
        ByteBuf encClientToServerTooSmall = null;
        ByteBuf encClientToServer = null;
        ByteBuf encClientToServerTotal = null;
        ByteBuf plainServer = null;
        try
        {
            client = clientContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(provider)
                    .Protocols(param.Protocols())
                    .Ciphers(param.Ciphers())
                    .Build());
            server = serverContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();

            plainClient = AllocateBuffer(param.Type(), MAX_PLAINTEXT_LENGTH + 100).WriteZero(MAX_PLAINTEXT_LENGTH + 100);
            plainClient2 = AllocateBuffer(param.Type(), 512).WriteZero(512);
            plainClientTotal = AllocateBuffer(param.Type(), plainClient.Capacity() + plainClient2.Capacity());
            plainClientTotal.WriteBytes(plainClient).WriteBytes(plainClient2);
            plainClient.ReaderIndex(0);
            plainClient2.ReaderIndex(0);

            // The capacity is designed to trigger an overflow condition.
            encClientToServerTooSmall = AllocateBuffer(param.Type(), MAX_PLAINTEXT_LENGTH + 28);
            encClientToServer = AllocateBuffer(param.Type(), client.GetSession().GetApplicationBufferSize());
            encClientToServerTotal = AllocateBuffer(param.Type(), client.GetSession().GetApplicationBufferSize() << 1);
            plainServer = AllocateBuffer(param.Type(), server.GetSession().GetApplicationBufferSize() << 1);

            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);

            int plainClientRemaining = plainClient.ReadableBytes();
            int tooSmallRemaining = encClientToServerTooSmall.WritableBytes();
            var result = Wrap(plainClient, encClientToServerTooSmall);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(plainClientRemaining - plainClient.ReadableBytes(), result.BytesConsumed());
            Assert.Equal(tooSmallRemaining - encClientToServerTooSmall.WritableBytes(), result.BytesProduced());

            result = Wrap(plainClient, encClientToServerTooSmall);
            Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());
            Assert.Equal(0, result.BytesConsumed());
            Assert.Equal(0, result.BytesProduced());

            plainClientRemaining = plainClient.ReadableBytes();
            int encClientToServerRemaining = encClientToServer.WritableBytes();
            result = Wrap(plainClient, encClientToServer);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(plainClientRemaining, result.BytesConsumed());
            Assert.Equal(encClientToServerRemaining - encClientToServer.WritableBytes(), result.BytesProduced());
            Assert.Equal(0, plainClient.ReadableBytes());

            int plainClient2Remaining = plainClient2.ReadableBytes();
            encClientToServerRemaining = encClientToServer.WritableBytes();
            result = Wrap(plainClient2, encClientToServer);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(plainClient2Remaining, result.BytesConsumed());
            Assert.Equal(encClientToServerRemaining - encClientToServer.WritableBytes(), result.BytesProduced());

            // Concatenate both encrypted buffers and unwrap in a single call.
            encClientToServerTotal.WriteBytes(encClientToServerTooSmall).WriteBytes(encClientToServer);
            int totalRemaining = encClientToServerTotal.ReadableBytes();
            result = server.Unwrap(encClientToServerTotal.AsMemory(0, totalRemaining),
                plainServer.AsMemory(0, plainServer.Capacity()).Span);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(totalRemaining, result.BytesConsumed());
            plainServer.WriterIndex(result.BytesProduced());
            Assert.Equal(plainClientTotal, plainServer);

            EngineResult Wrap(ByteBuf src, ByteBuf dst)
            {
                var wrapped = client.Wrap(src.ReadableMemory.Span, dst.AsMemory(dst.WriterIndex(), dst.WritableBytes()));
                src.SkipBytes(wrapped.BytesConsumed());
                dst.WriterIndex(dst.WriterIndex() + wrapped.BytesProduced());
                return wrapped;
            }
        }
        finally
        {
            plainClient?.Release();
            plainClient2?.Release();
            plainClientTotal?.Release();
            encClientToServerTooSmall?.Release();
            encClientToServer?.Release();
            encClientToServerTotal?.Release();
            plainServer?.Release();
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestUnwrapFullRecordIntoBufferSizedForThePlaintext(SSLEngineTestParam param, bool referenceCounted)
    {
        var (client, server, clientContext, serverContext) = NewJdkCompatibilityModeEngines(param, referenceCounted);
        ByteBuf enc = null;
        ByteBuf plain = null;
        try
        {
            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);

            byte[] data = new byte[MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            enc = WrapFullRecord(param, client, data);
            int recordLength = enc.ReadableBytes();

            // The record includes cipher overhead, but only the plaintext needs to fit.
            plain = AllocateBuffer(param.Type(), MAX_PLAINTEXT_LENGTH);
            var result = UnwrapRecord(server, enc, plain);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(recordLength, result.BytesConsumed());
            Assert.Equal(MAX_PLAINTEXT_LENGTH, result.BytesProduced());
            Assert.Equal(0, enc.ReadableBytes());
            Assert.Equal(MAX_PLAINTEXT_LENGTH, server.GetSession().GetApplicationBufferSize());
            Assert.Equal(data, ByteBufUtil.GetBytes(plain));
        }
        finally
        {
            plain?.Release();
            enc?.Release();
            client.Release();
            server.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestUnwrapFullRecordIntoTooSmallBufferReportsOverflow(SSLEngineTestParam param, bool referenceCounted)
    {
        var (client, server, clientContext, serverContext) = NewJdkCompatibilityModeEngines(param, referenceCounted);
        ByteBuf enc = null;
        ByteBuf tooSmall = null;
        ByteBuf plain = null;
        try
        {
            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);

            byte[] data = new byte[MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            enc = WrapFullRecord(param, client, data);
            int recordLength = enc.ReadableBytes();

            tooSmall = AllocateBuffer(param.Type(), MAX_PLAINTEXT_LENGTH - 1);
            var result = UnwrapRecord(server, enc, tooSmall);
            Assert.Equal(Status.BUFFER_OVERFLOW, result.GetStatus());
            Assert.Equal(0, result.BytesConsumed());
            Assert.Equal(0, result.BytesProduced());
            Assert.Equal(recordLength, enc.ReadableBytes());

            // The caller is told how much space the record may need.
            Assert.Equal(MAX_RECORD_SIZE, server.GetSession().GetApplicationBufferSize());

            plain = AllocateBuffer(param.Type(), server.GetSession().GetApplicationBufferSize());
            result = UnwrapRecord(server, enc, plain);
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(recordLength, result.BytesConsumed());
            Assert.Equal(MAX_PLAINTEXT_LENGTH, result.BytesProduced());
            Assert.Equal(data, ByteBufUtil.GetBytes(plain));
        }
        finally
        {
            plain?.Release();
            tooSmall?.Release();
            enc?.Release();
            client.Release();
            server.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public async Task TestUnwrapRecordLongerThanMaxRecordSizeFails(SSLEngineTestParam param, bool referenceCounted)
    {
        var (client, server, clientContext, serverContext) = NewJdkCompatibilityModeEngines(param, referenceCounted);
        ByteBuf header = null;
        ByteBuf dst = null;
        try
        {
            await Handshake(param.Type(), param.Delegate(), client, server, TestContext.Current.CancellationToken);

            // Only the header of an application data record longer than any valid record.
            const int length = MAX_RECORD_SIZE + 1;
            header = AllocateBuffer(param.Type(), SslUtils.SSL_RECORD_HEADER_LENGTH);
            header.WriteByte(SslUtils.SSL_CONTENT_TYPE_APPLICATION_DATA).WriteByte(3).WriteByte(3).WriteShort(length);
            dst = AllocateBuffer(param.Type(), MAX_PLAINTEXT_LENGTH);
            var exception = Assert.Throws<AuthenticationException>(() => UnwrapRecord(server, header, dst));
            Assert.Contains("Illegal packet length", exception.Message);
        }
        finally
        {
            dst?.Release();
            header?.Release();
            client.Release();
            server.Release();
            clientContext.Release();
            serverContext.Release();
        }
    }

    private static (ReferenceCountedOpenSslEngine, ReferenceCountedOpenSslEngine,
        ReferenceCountedOpenSslContext, ReferenceCountedOpenSslContext) NewJdkCompatibilityModeEngines(
        SSLEngineTestParam param, bool referenceCounted)
    {
        var (clientContext, serverContext) = NewContexts(param, referenceCounted);
        ReferenceCountedOpenSslEngine client = null;
        try
        {
            client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
            var server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            return (client, server, clientContext, serverContext);
        }
        catch
        {
            client?.Release();
            clientContext.Release();
            serverContext.Release();
            throw;
        }
    }

    private static (ReferenceCountedOpenSslContext, ReferenceCountedOpenSslContext) NewContexts(
        SSLEngineTestParam param, bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var cert = SSLEngineTest.GetCachedCertificate();
        var clientContext = OpenSslEngineTestParam.WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(cert.GetCertificate())
            .SslProvider(provider)
            .Protocols(param.Protocols())
            .Ciphers(param.Ciphers())
            .EndpointIdentificationAlgorithm(null)
            .Build());
        try
        {
            var serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(provider)
                    .Protocols(param.Protocols())
                    .Ciphers(param.Ciphers())
                    .Build());
            return (clientContext, serverContext);
        }
        catch
        {
            clientContext.Release();
            throw;
        }
    }

    // Wrap a full plaintext fragment into one TLS record and return it ready to read.
    private static ByteBuf WrapFullRecord(SSLEngineTestParam param, ReferenceCountedOpenSslEngine client, byte[] data)
    {
        var plain = AllocateBuffer(param.Type(), data.Length);
        ByteBuf enc = null;
        try
        {
            plain.WriteBytes(data);
            enc = AllocateBuffer(param.Type(), client.GetSession().GetPacketBufferSize());
            var result = client.Wrap(plain.ReadableMemory.Span, enc.AsMemory(0, enc.Capacity()));
            Assert.Equal(Status.OK, result.GetStatus());
            Assert.Equal(data.Length, result.BytesConsumed());
            enc.WriterIndex(result.BytesProduced());
            Assert.True(enc.ReadableBytes() - SslUtils.SSL_RECORD_HEADER_LENGTH > MAX_PLAINTEXT_LENGTH);
            return enc;
        }
        catch
        {
            enc?.Release();
            throw;
        }
        finally
        {
            plain.Release();
        }
    }

    private static EngineResult UnwrapRecord(ReferenceCountedOpenSslEngine server, ByteBuf enc, ByteBuf plain)
    {
        var result = server.Unwrap(enc.AsMemory(enc.ReaderIndex(), enc.ReadableBytes()),
            plain.AsMemory(plain.WriterIndex(), plain.WritableBytes()).Span);
        enc.SkipBytes(result.BytesConsumed());
        plain.WriterIndex(plain.WriterIndex() + result.BytesProduced());
        return result;
    }

    private static async Task WithClientEngine(SSLEngineTestParam param, bool referenceCounted,
        CancellationToken cancellationToken, Action<ReferenceCountedOpenSslEngine> test, bool jdkCompatibilityMode = true)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var clientContext = NewClientContext(param, provider);
        ReferenceCountedOpenSslContext serverContext = null;
        ReferenceCountedOpenSslEngine client = null;
        ReferenceCountedOpenSslEngine server = null;
        try
        {
            var certificate = SSLEngineTest.GetCachedCertificate();
            serverContext = OpenSslEngineTestParam.WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm)certificate.GetKeyPair(), certificate.GetCertificate())
                    .SslProvider(provider)
                    .Protocols(param.Protocols())
                    .Ciphers(param.Ciphers())
                    .Build());
            if (jdkCompatibilityMode)
            {
                client = clientContext.NewEngine(UnpooledByteBufAllocator.Default);
                server = serverContext.NewEngine(UnpooledByteBufAllocator.Default);
            }
            else
            {
                client = clientContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
                server = serverContext.NewHandler(UnpooledByteBufAllocator.Default).OpenSslEngine();
            }

            await Handshake(param.Type(), param.Delegate(), client, server, cancellationToken);
            test(client);
        }
        finally
        {
            client?.Release();
            server?.Release();
            clientContext.Release();
            serverContext?.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestRSASSAPSS(SSLEngineTestParam param, bool referenceCounted)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        return OpenSslJdkSslEngineInteroptTest.RunTest(provider, provider,
            fixture => fixture.TestRSASSAPSS(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestSessionLocalWhenNonMutualWithKeyManager(SSLEngineTestParam param, bool referenceCounted)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        return OpenSslJdkSslEngineInteroptTest.RunTest(provider, provider,
            fixture => fixture.TestSessionLocalWhenNonMutualWithKeyManager(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewProviderTestParams))]
    public Task TestSessionLocalWhenNonMutualWithoutKeyManager(SSLEngineTestParam param, bool referenceCounted)
    {
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        return OpenSslJdkSslEngineInteroptTest.RunTest(provider, provider,
            fixture => fixture.TestSessionLocalWhenNonMutualWithoutKeyManager(param), TestContext.Current.CancellationToken);
    }

    public static TheoryData<SSLEngineTestParam> NewTestParams()
    {
        var combinations = new List<OpenSslEngineTestParam>();
        foreach (BufferType type in Enum.GetValues<BufferType>())
        {
            Expand(SSLEngineTest.ProtocolCipherCombo.Tlsv12());
            if (OpenSsl.IsTlsv13Supported())
            {
                Expand(SSLEngineTest.ProtocolCipherCombo.Tlsv13());
            }

            void Expand(SSLEngineTest.ProtocolCipherCombo combo)
            {
                OpenSslEngineTestParam.ExpandCombinations(new SSLEngineTestParam(type, combo, false), combinations);
                OpenSslEngineTestParam.ExpandCombinations(new SSLEngineTestParam(type, combo, true), combinations);
            }
        }

        return new TheoryData<SSLEngineTestParam>(combinations);
    }

    private static void RunDelegatedTasks(DelayingExecutor executor, EngineResult result,
        ReferenceCountedOpenSslEngine engine)
    {
        if (result.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
        {
            while (engine.GetDelegatedTask() is { } task)
            {
                if (executor == null)
                {
                    task();
                }
                else
                {
                    executor.Execute(task);
                }
            }
        }
    }

    private static ByteBuf AllocateBuffer(BufferType type, int length)
    {
        return type switch
        {
            BufferType.Direct => Unpooled.DirectBuffer(length),
            BufferType.Heap => Unpooled.Buffer(length),
            BufferType.Mixed => Random.Shared.Next(2) == 0 ? Unpooled.DirectBuffer(length) : Unpooled.Buffer(length),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    private static ByteBuf IncreaseDstBuffer(int maxBufferSize, BufferType type, ByteBuf buffer)
    {
        Assert.SkipWhen(maxBufferSize == buffer.WritableBytes(), "Destination already has the requested capacity.");
        var larger = AllocateBuffer(type, maxBufferSize + buffer.ReadableBytes());
        larger.WriteBytes(buffer);
        buffer.Release();
        return larger;
    }

    private static bool AssertHandshakeStatus(ReferenceCountedOpenSslEngine engine, EngineResult result)
    {
        if (result.GetHandshakeStatus() == HandshakeStatus.FINISHED)
        {
            Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, engine.GetHandshakeStatus());
            return true;
        }

        return false;
    }

    private static async Task Handshake(BufferType type, bool @delegate, ReferenceCountedOpenSslEngine client,
        ReferenceCountedOpenSslEngine server, CancellationToken cancellationToken, bool extraData = false)
    {
        var executor = @delegate ? new DelayingExecutor() : null;
        var clientToServer = AllocateBuffer(type, client.GetSession().GetPacketBufferSize());
        var serverToClient = AllocateBuffer(type, server.GetSession().GetPacketBufferSize() * (extraData ? 2 : 1));
        var serverApp = AllocateBuffer(type, server.GetSession().GetApplicationBufferSize());
        var clientApp = AllocateBuffer(type, client.GetSession().GetApplicationBufferSize());
        var empty = AllocateBuffer(type, 0);
        try
        {
            Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, client.GetHandshakeStatus());
            Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, server.GetHandshakeStatus());
            client.BeginHandshake();
            server.BeginHandshake();
            bool clientFinished = false;
            bool serverFinished = false;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!clientFinished)
                {
                    clientFinished = Wrap(client, ref clientToServer);
                }

                if (!serverFinished)
                {
                    serverFinished = Wrap(server, ref serverToClient);
                    if (extraData && serverFinished)
                    {
                        var output = serverToClient.AsMemory(serverToClient.WriterIndex(), serverToClient.WritableBytes());
                        var result = server.Wrap(new byte[8], output);
                        Assert.Equal(8, result.BytesConsumed());
                        serverToClient.WriterIndex(serverToClient.WriterIndex() + result.BytesProduced());
                    }
                }

                // TLS 1.3 can deliver session updates after the main handshake.
                if (!clientFinished || client.GetSession().GetProtocol() == "TLSv1.3")
                {
                    if (serverToClient.IsReadable())
                    {
                        clientFinished |= Unwrap(client, serverToClient, ref clientApp);
                    }
                }
                else if (!extraData)
                {
                    Assert.Equal(0, serverToClient.ReadableBytes());
                }

                if (!serverFinished)
                {
                    if (clientToServer.IsReadable())
                    {
                        serverFinished = Unwrap(server, clientToServer, ref serverApp);
                    }
                }
                else if (!extraData)
                {
                    Assert.False(clientToServer.IsReadable());
                }

                clientToServer.DiscardReadBytes();
                serverToClient.DiscardReadBytes();
                serverApp.Clear();
                clientApp.Clear();

                if (executor != null && (client.GetHandshakeStatus() == HandshakeStatus.NEED_TASK ||
                                         server.GetHandshakeStatus() == HandshakeStatus.NEED_TASK))
                {
                    await Task.Delay(1, cancellationToken);
                }
            }
            while (!clientFinished || !serverFinished ||
                   (!extraData && (clientToServer.IsReadable() || serverToClient.IsReadable())));
        }
        finally
        {
            empty.Release();
            clientToServer.Release();
            serverToClient.Release();
            serverApp.Release();
            clientApp.Release();
            if (executor != null)
            {
                await executor.ShutdownAndAwaitTermination(TimeSpan.FromSeconds(5));
            }
        }

        bool Wrap(ReferenceCountedOpenSslEngine engine, ref ByteBuf output)
        {
            int position = output.WriterIndex();
            var result = engine.Wrap(empty.ReadableMemory.Span, output.AsMemory(position, output.WritableBytes()));
            RunDelegatedTasks(executor, result, engine);
            Assert.Equal(empty.ReadableBytes(), result.BytesConsumed());
            // Memory has no position. Advancing the index checks the reported count against capacity.
            output.WriterIndex(position + result.BytesProduced());
            bool finished = AssertHandshakeStatus(engine, result);
            if (result.GetStatus() == Status.BUFFER_OVERFLOW)
            {
                output = IncreaseDstBuffer(engine.GetSession().GetPacketBufferSize(), type, output);
            }

            return finished;
        }

        bool Unwrap(ReferenceCountedOpenSslEngine engine, ByteBuf input, ref ByteBuf output)
        {
            var result = engine.Unwrap(input.AsMemory(input.ReaderIndex(), input.ReadableBytes()),
                output.AsMemory(output.WriterIndex(), output.WritableBytes()).Span);
            RunDelegatedTasks(executor, result, engine);
            input.SkipBytes(result.BytesConsumed());
            Assert.Equal(0, result.BytesProduced());
            bool finished = AssertHandshakeStatus(engine, result);
            if (result.GetStatus() == Status.BUFFER_OVERFLOW)
            {
                output = IncreaseDstBuffer(engine.GetSession().GetApplicationBufferSize(), type, output);
            }

            return finished;
        }
    }

    internal static int Handshake(ReferenceCountedOpenSslEngine client, ReferenceCountedOpenSslEngine server)
    {
        Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, client.GetHandshakeStatus());
        Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, server.GetHandshakeStatus());
        client.BeginHandshake();
        server.BeginHandshake();
        int tasks = 0;
        byte[] clientToServer = new byte[65536];
        byte[] serverToClient = new byte[65536];
        byte[] plaintext = new byte[65536];
        int clientBytes = 0;
        int serverBytes = 0;

        do
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            tasks += WrapHandshake(client, ref clientToServer, ref clientBytes);
            tasks += WrapHandshake(server, ref serverToClient, ref serverBytes);

            // TLS 1.3 can deliver session tickets after the main handshake completes.
            tasks += UnwrapHandshake(client, serverToClient, ref serverBytes, plaintext);
            tasks += UnwrapHandshake(server, clientToServer, ref clientBytes, plaintext);
        }
        while (client.GetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING ||
               server.GetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING ||
               clientBytes != 0 || serverBytes != 0);

        return tasks;
    }

    private static int WrapHandshake(ReferenceCountedOpenSslEngine engine, ref byte[] output, ref int count)
    {
        int tasks = RunTasks(engine);
        if (engine.GetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING)
        {
            var result = engine.Wrap([], output.AsMemory(count));
            Assert.Equal(0, result.BytesConsumed());
            count += result.BytesProduced();
            tasks += RunTasks(engine);

            if (result.GetStatus() == Status.BUFFER_OVERFLOW)
            {
                Array.Resize(ref output, output.Length * 2);
            }
        }

        return tasks;
    }

    private static int UnwrapHandshake(ReferenceCountedOpenSslEngine engine, byte[] input, ref int count, byte[] plaintext)
    {
        if (count == 0)
        {
            return 0;
        }

        var result = engine.Unwrap(input.AsMemory(0, count), plaintext);
        Assert.Equal(0, result.BytesProduced());
        int consumed = result.BytesConsumed();
        count -= consumed;
        if (count > 0)
        {
            input.AsSpan(consumed, count).CopyTo(input);
        }

        return RunTasks(engine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestWrapBuffersNoWritePendingError(bool compatibility)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var contexts = new OpenSslSessionCacheTest.Contexts();
        var client = contexts.Client.NewEngine0(UnpooledByteBufAllocator.Default, "localhost", 443, compatibility);
        var server = contexts.Server.NewEngine0(UnpooledByteBufAllocator.Default, null, -1, compatibility);
        try
        {
            Handshake(client, server);
            byte[] src = RandomNumberGenerator.GetBytes(1024 * 10);
            byte[] dst = new byte[1];
            for (int i = 0; i < 100; i++)
            {
                Assert.Equal(Status.BUFFER_OVERFLOW, client.Wrap(src, dst).GetStatus());
            }
        }
        finally
        {
            client.Release();
            server.Release();
        }
    }

    private protected static int Pump(ReferenceCountedOpenSslEngine sender, ReferenceCountedOpenSslEngine receiver)
    {
        int tasks = RunTasks(sender);
        byte[] output = new byte[65536];
        byte[] plaintext = new byte[65536];
        // SSLEngineTest.handshake wraps an empty source on every unfinished engine.
        if (sender.GetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING)
        {
            var result = sender.Wrap([], output);
            Assert.Equal(0, result.BytesConsumed());
            var data = output.AsMemory(0, result.BytesProduced());
            while (!data.IsEmpty)
            {
                tasks += RunTasks(receiver);
                var read = receiver.Unwrap(data, plaintext);
                Assert.True(read.BytesConsumed() > 0, read.GetHandshakeStatus().ToString());
                Assert.Equal(0, read.BytesProduced());
                data = data[read.BytesConsumed()..];
            }
        }

        return tasks;
    }

    private static int RunTasks(ReferenceCountedOpenSslEngine engine)
    {
        int count = 0;
        while (engine.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
        {
            var task = engine.GetDelegatedTask();
            Assert.NotNull(task);
            Assert.Null(engine.GetDelegatedTask());
            task();
            count++;
        }

        return count;
    }
}
