using System;
using System.Collections.Generic;
using System.Security.Authentication;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslContextLifecycleTest
{
    internal sealed class Context : ReferenceCountedOpenSslContext
    {
        internal Context(int mode, IEnumerable<string> ciphers = null)
            : base(mode, ciphers, IdentityCipherSuiteFilter.INSTANCE, false, true)
        {
        }

        internal SSLContext Handle => Ctx;
    }

    [Theory]
    [InlineData(SSL.SSL_MODE_SERVER)]
    [InlineData(SSL.SSL_MODE_CLIENT)]
    public void ReleaseClosesContextOnlyAfterLastReference(int mode)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var ctx = new Context(mode);
        SSLContext handle = ctx.Handle;
        Assert.Equal(mode == SSL.SSL_MODE_CLIENT, ctx.IsClient());
        Assert.Equal(1, ctx.RefCnt());
        Assert.Equal(handle.DangerousGetHandle(), ctx.SslCtxPointer());
        int expected = SSL.SSL_OP_NO_SSLV3 | SSL.SSL_OP_NO_TLSV1 | SSL.SSL_OP_NO_TLSV1_1
            | SSL.SSL_OP_NO_TICKET | SSL.SSL_OP_NO_COMPRESSION | SSL.SSL_OP_CIPHER_SERVER_PREFERENCE;
        Assert.Equal(expected, SSLContext.GetOptions(handle) & expected);
        Assert.NotEqual(0, SSLContext.GetMode(handle) & SSL.SSL_MODE_ACCEPT_MOVING_WRITE_BUFFER);
        Assert.Same(ctx, ctx.Touch().Touch("context").Retain(2));
        Assert.Equal(3, ctx.RefCnt());
        Assert.False(ctx.Release(2));
        using var engine = ctx.NewConnection();
        Assert.Equal(2, ctx.RefCnt());
        Assert.False(ctx.Release());
        Assert.False(handle.IsClosed);
        engine.Dispose();
        Assert.True(handle.IsClosed);
        Assert.Equal(0, ctx.RefCnt());
        Assert.Throws<IllegalReferenceCountException>(() => ctx.NewConnection());
        Assert.Throws<IllegalReferenceCountException>(() => ctx.SslCtxPointer());
        Assert.Throws<IllegalReferenceCountException>(() => ctx.Release());
    }

    [Fact]
    public void FailedEngineCreationReleasesParentReference()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var ctx = new Context(SSL.SSL_MODE_CLIENT);
        try
        {
            ctx.Handle.Dispose();
            Assert.Throws<ObjectDisposedException>(() => ctx.NewConnection());
            Assert.Equal(1, ctx.RefCnt());
        }
        finally
        {
            Assert.True(ctx.Release());
        }
    }

    [Fact]
    public void RejectInvalidModeAndUnsupportedCipher()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        Assert.Throws<ArgumentException>(() => new Context(SSL.SSL_MODE_COMBINED));
        var failure = Assert.Throws<AuthenticationException>(() => new Context(SSL.SSL_MODE_CLIENT, ["invalid"]));
        Assert.IsType<ArgumentException>(failure.InnerException);
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", 0x0303)]
    [InlineData("TLS_AES_128_GCM_SHA256", 0x0304)]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", 0x0303, SSL.SSL_SELECTOR_FAILURE_NO_ADVERTISE)]
    [InlineData("TLS_AES_128_GCM_SHA256", 0x0304, SSL.SSL_SELECTOR_FAILURE_CHOOSE_MY_LAST_PROTOCOL)]
    public void NegotiatesConfiguredCipher(string cipher, int version, int? disjointSelector = null)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable() && OpenSsl.IsCipherSuiteAvailable(cipher), "Cipher unavailable.");
        var clientCtx = new Context(SSL.SSL_MODE_CLIENT, [cipher, cipher]);
        try
        {
            Assert.Equal(cipher, Assert.Single(clientCtx.CipherSuites()));
            var serverCtx = new Context(SSL.SSL_MODE_SERVER);
            try
            {
                SSLContext.SetAlpnProtos(clientCtx.Handle, ["http/1.1", "h2"], SSL.SSL_SELECTOR_FAILURE_NO_ADVERTISE);
                SSLContext.SetAlpnProtos(serverCtx.Handle, disjointSelector.HasValue ? ["other"] : ["h2", "http/1.1"],
                    disjointSelector ?? SSL.SSL_SELECTOR_FAILURE_NO_ADVERTISE);
                using var client = clientCtx.NewConnection();
                using var server = serverCtx.NewConnection();
                SetKeyMaterial(server);
                var clientBio = SSL.BioNewByteBuffer(client, 65536);
                var serverBio = SSL.BioNewByteBuffer(server, 65536);
                Memory<byte> request = new byte[1].AsMemory(0, 0);
                Memory<byte> response = new byte[1].AsMemory(0, 0);
                bool clientDone = false;
                bool serverDone = false;
                for (int i = 0; i < 10 && !(clientDone && serverDone); i++)
                {
                    clientDone = DoHandshake(client, clientBio, ref response);
                    request = Append(request, OpenSslByteBufferHandshakeTest.Flush(clientBio));
                    serverDone = DoHandshake(server, serverBio, ref request);
                    response = Append(response, OpenSslByteBufferHandshakeTest.Flush(serverBio));
                }

                Assert.True(clientDone);
                Assert.True(serverDone);
                string expectedProtocol = disjointSelector.HasValue ? null : "h2";
                Assert.Equal(expectedProtocol, SSL.GetAlpnSelected(client));
                Assert.Equal(expectedProtocol, SSL.GetAlpnSelected(server));
                Assert.Equal(version, SSL.GetVersionInt(client));
                Assert.Equal(version, SSL.GetVersionInt(server));
                string expected = CipherSuiteConverter.ToOpenSsl(cipher, false);
                Assert.Equal(expected, SSL.GetCipherForSSL(client));
                Assert.Equal(expected, SSL.GetCipherForSSL(server));
            }
            finally
            {
                Assert.True(serverCtx.Release());
            }
        }
        finally
        {
            Assert.True(clientCtx.Release());
        }
    }
}
