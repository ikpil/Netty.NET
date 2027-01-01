using System;
using System.Security.Authentication;
using System.Security.Cryptography;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslServerContextTest
{
    [Fact]
    public void RequireServerIdentity()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        Assert.Throws<AuthenticationException>(() => new ReferenceCountedOpenSslServerContext());
    }

    [Fact]
    public void RequireRejectsMissingClientCertificate()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=server")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            clientAuth: ClientAuth.REQUIRE, useTasks: false);
        try
        {
            using var server = context.NewConnection();
            using var clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
            using var client = SSL.NewSSL(clientCtx, false);
            var clientBio = SSL.BioNewByteBuffer(client, 65536);
            var serverBio = SSL.BioNewByteBuffer(server, 65536);
            Memory<byte> response = new byte[1].AsMemory(0, 0);
            Assert.False(DoHandshake(client, clientBio, ref response));
            var request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
            Assert.False(DoHandshake(server, serverBio, ref request));
            response = OpenSslByteBufferHandshakeTest.Flush(serverBio);
            DoHandshake(client, clientBio, ref response);
            request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
            SSL.BioSetByteBuffer(serverBio, request, request.Length, false);
            try
            {
                int result = SSL.DoHandshake(server);
                Assert.Equal(1, SSL.GetError(server, result));
                Assert.Contains(OpenSsl.IsBoringSSL() ? "PEER_DID_NOT_RETURN_A_CERTIFICATE"
                    : "peer did not return a certificate", SSL.GetLastError());
            }
            finally
            {
                SSL.BioClearByteBuffer(serverBio);
                SSL.ClearError();
            }
        }
        finally
        {
            Assert.True(context.Release());
        }
    }

    [Theory]
    [InlineData(ClientAuth.NONE, SSL.SSL_CVERIFY_NONE)]
    [InlineData(ClientAuth.OPTIONAL, SSL.SSL_CVERIFY_OPTIONAL)]
    [InlineData(ClientAuth.REQUIRE, SSL.SSL_CVERIFY_REQUIRED)]
    public void SetClientAuthPerEngine(ClientAuth mode, int verify)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var serverBundle = new CertificateBuilder().Rsa2048().Subject("cn=server")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        var clientBundle = new CertificateBuilder().Rsa2048().Subject("cn=client")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var serverCert = serverBundle.GetCertificate();
        using var clientCert = clientBundle.GetCertificate();
        using var serverKey = (AsymmetricAlgorithm)serverBundle.GetKeyPair();
        using var clientKey = (AsymmetricAlgorithm)clientBundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext([clientCert], keyCertChain: [serverCert],
            key: serverKey, clientAuth: mode, sessionCacheSize: 42, sessionTimeout: 60, useTasks: false);
        try
        {
            Assert.Equal(SSL.SSL_CVERIFY_NONE, serverCtx.Ctx.State.VerifyMode);
            Assert.True(serverCtx.SessionContext().IsSessionCacheEnabled());
            Assert.Equal(42, serverCtx.SessionContext().GetSessionCacheSize());
            Assert.Equal(60, SSLContext.GetSessionCacheTimeout(serverCtx.Ctx));
            var clientCtx = new ReferenceCountedOpenSslClientContext([serverCert],
                keyCertChain: mode == ClientAuth.REQUIRE ? [clientCert] : null,
                key: mode == ClientAuth.REQUIRE ? clientKey : null, targetHost: "server", useTasks: false);
            try
            {
                var clientEngine = clientCtx.NewEngine(UnpooledByteBufAllocator.Default);
                ReferenceCountedOpenSslEngine serverEngine = null;
                try
                {
                    serverEngine = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
                    var client = clientCtx.Ctx.State.Engines.Get(clientEngine.SslPointer());
                    var server = serverCtx.Ctx.State.Engines.Get(serverEngine.SslPointer());
                    Assert.Equal(verify, server.State.VerifyMode);
                    Assert.Equal(10, server.State.VerifyDepth);
                    OpenSslEngineTest.Handshake(clientEngine, serverEngine);
                    Assert.Null(client.PendingException);
                    Assert.Null(server.PendingException);
                }
                finally
                {
                    serverEngine?.Release();
                    clientEngine.Release();
                }
            }
            finally
            {
                Assert.True(clientCtx.Release());
            }
        }
        finally
        {
            Assert.True(serverCtx.Release());
        }
    }
}
