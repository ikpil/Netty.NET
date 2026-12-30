using System;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslClientContextTest
{
    [Fact]
    public void RejectIncompleteKeyMaterial()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        Assert.Throws<ArgumentException>(() => new ReferenceCountedOpenSslClientContext(keyCertChain: []));
        Assert.Throws<ArgumentException>(() => new ReferenceCountedOpenSslClientContext(key: new object()));
    }

    [Fact]
    public void VerifyServerAndReleaseContextAfterEngine()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using var server = SSL.NewSSL(serverCtx, true);
        using var cert = X509CertificateLoader.LoadCertificate(SetKeyMaterial(server));
        var context = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost",
            sessionCacheSize: long.MaxValue, sessionTimeout: 123, useTasks: false);
        var handle = context.Ctx;
        using var client = context.NewConnection();
        Assert.False(context.Release());
        Assert.Equal(SSL.SSL_CVERIFY_OPTIONAL, client.State.VerifyMode);
        Assert.Equal(10, client.State.VerifyDepth);
        Assert.True(context.SessionContext().IsSessionCacheEnabled());
        Assert.Equal(int.MaxValue, context.SessionContext().GetSessionCacheSize());
        Assert.Equal(123, context.SessionContext().GetSessionTimeout());
        Assert.Equal(123, SSLContext.GetSessionCacheTimeout(handle));
        Handshake(client, server);
        client.Dispose();
        Assert.True(handle.IsClosed);
    }

    internal static (ByteBufferBio Client, ByteBufferBio Server) Handshake(
        SSL.Connection client, SSL.Connection server)
    {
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
        return (clientBio, serverBio);
    }
}
