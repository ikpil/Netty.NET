using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslSessionCacheTest
{
    internal sealed class Contexts : IDisposable
    {
        private const string Cipher = "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256";
        private readonly X509Certificate2 _cert;
        private readonly AsymmetricAlgorithm _key;
        internal readonly ReferenceCountedOpenSslServerContext Server;
        internal readonly ReferenceCountedOpenSslClientContext Client;

        internal Contexts()
        {
            var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
                .SetIsCertificateAuthority(true).BuildSelfSigned();
            _cert = bundle.GetCertificate();
            _key = (AsymmetricAlgorithm)bundle.GetKeyPair();
            Server = new ReferenceCountedOpenSslServerContext(keyCertChain: [_cert], key: _key,
                ciphers: [Cipher], sessionCacheSize: 2, useTasks: false);
            Client = new ReferenceCountedOpenSslClientContext([_cert], targetHost: "localhost",
                ciphers: [Cipher], useTasks: false);
        }

        internal OpenSslSessionId Connect()
        {
            using var client = Client.NewConnection();
            using var server = Server.NewConnection();
            OpenSslClientContextTest.Handshake(client, server);
            Assert.NotEmpty(server.Session.Id.CloneBytes());
            return server.Session.Id;
        }

        public void Dispose()
        {
            Client.Release();
            Server.Release();
            _key.Dispose();
            _cert.Dispose();
        }
    }

    [Fact]
    public void EvictInInsertionOrderAndDrainOnReduction()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Server.SessionContext();
        var first = pair.Connect();
        var second = pair.Connect();
        var session = cache.GetSession(first.CloneBytes());
        Assert.True(session.IsValid(session.CreationTime + 300000));
        Assert.False(session.IsValid(session.CreationTime + 300001));
        var third = pair.Connect();
        Assert.False(session.IsValid());
        Assert.False(cache.IsInCache(first));
        Assert.Equal(new[] { second, third }, cache.GetIds());
        cache.SetSessionCacheSize(1);
        Assert.Empty(cache.GetIds());
        pair.Connect();
        cache.SetSessionTimeout(301);
        Assert.Single(cache.GetIds());
        cache.SetSessionTimeout(300);
        Assert.Empty(cache.GetIds());
        cache.SetSessionCacheSize(0);
        pair.Connect();
        Assert.Empty(cache.GetIds());
    }

    [Fact]
    public void RetainLookupAcrossRemovalAndClearOnDisable()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Server.SessionContext();
        var id = pair.Connect();
        var callbacks = pair.Server.Ctx.State.SessionCache;
        using var engine = pair.Server.NewConnection();
        IntPtr session = callbacks.GetSession(engine.DangerousGetHandle(), id.CloneBytes());
        Assert.NotEqual(IntPtr.Zero, session);
        try
        {
            Assert.Equal(id, engine.Session.Id);
            cache.SetSessionCacheEnabled(false);
            Assert.Empty(cache.GetIds());
            Assert.Equal(id.CloneBytes(), SSLSession.GetSessionId(session));
            Assert.Equal(IntPtr.Zero, callbacks.GetSession(engine.DangerousGetHandle(), id.CloneBytes()));
        }
        finally
        {
            SSLSession.Free(session);
        }
    }

    [Fact]
    public void InvalidSessionIsExcludedFromSnapshotAndRemovedOnLookup()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Server.SessionContext();
        var id = pair.Connect();
        cache.GetSession(id.CloneBytes()).Invalidate();
        Assert.Empty(cache.GetIds());
        Assert.True(cache.IsInCache(id));
        Assert.Null(cache.GetSession(id.CloneBytes()));
        Assert.False(cache.IsInCache(id));
    }
}
