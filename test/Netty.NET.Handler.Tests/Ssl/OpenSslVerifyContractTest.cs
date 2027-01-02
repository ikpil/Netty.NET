using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Ssl.Tcnative.CertificateVerifier;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslVerifyContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ContextSetting(SSLContext ctx);

    [Theory]
    [InlineData(SSL.SSL_CVERIFY_NONE, 0)]
    [InlineData(SSL.SSL_CVERIFY_OPTIONAL, 1)]
    [InlineData(SSL.SSL_CVERIFY_REQUIRED, 3)]
    [InlineData(999, 3)]
    public void VerifyModeAndDepthAreCopiedThenUpdatedIndependently(int level, int expected)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var contextMode = LibSsl.Bind<ContextSetting>("SSL_CTX_get_verify_mode");
        var contextDepth = LibSsl.Bind<ContextSetting>("SSL_CTX_get_verify_depth");
        var mode = LibSsl.Bind<LibSsl.SslOperation>("SSL_get_verify_mode");
        var depth = LibSsl.Bind<LibSsl.SslOperation>("SSL_get_verify_depth");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        SSLContext.SetVerify(ctx, level, -1);
        Assert.Equal(100, contextDepth(ctx));
        SSLContext.SetVerify(ctx, SSL.SSL_CVERIFY_IGNORED, 10);
        Assert.Equal(expected, contextMode(ctx));
        Assert.Equal(10, contextDepth(ctx));

        using SSL.Connection ssl = SSL.NewSSL(ctx, true);
        SSLContext.SetVerify(ctx, SSL.SSL_CVERIFY_NONE, 5);
        Assert.Equal(expected, mode(ssl));
        Assert.Equal(10, depth(ssl));

        SSL.SetVerify(ssl, SSL.SSL_CVERIFY_IGNORED, 0);
        Assert.Equal(expected, mode(ssl));
        Assert.Equal(0, depth(ssl));
        SSL.SetVerify(ssl, SSL.SSL_CVERIFY_REQUIRED, -1);
        Assert.Equal(3, mode(ssl));
        Assert.Equal(0, depth(ssl));
        Assert.Equal(0, contextMode(ctx));
        Assert.Equal(5, contextDepth(ctx));
    }

    private const int BUFFER_SIZE = 64 * 1024;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate CLong VerifyResult(SSL.Connection ssl);

    private sealed class RecordingVerifier : CertificateVerifier
    {
        internal int Result { get; init; }
        internal Exception Failure { get; init; }
        internal IntPtr Connection { get; private set; }
        internal byte[][] Chain { get; private set; }
        internal string Algorithm { get; private set; }
        internal int Calls { get; private set; }

        public override int Verify(IntPtr ssl, byte[][] x509, string authAlgorithm)
        {
            Calls++;
            Connection = ssl;
            Chain = x509;
            Algorithm = authAlgorithm;
            if (Failure != null)
            {
                throw Failure;
            }

            return Result;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MutualHandshakePassesThePeerCertificateToEachVerifier(bool tls12)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        if (tls12)
        {
            SSLContext.SetOptions(serverCtx, SSL.SSL_OP_NO_TLSV1_3);
            SSLContext.SetOptions(clientCtx, SSL.SSL_OP_NO_TLSV1_3);
        }

        var replaced = new RecordingVerifier { Result = X509_V_ERR_CERT_REJECTED };
        var serverVerifier = new RecordingVerifier { Result = X509_V_OK };
        var clientVerifier = new RecordingVerifier { Result = X509_V_OK };
        SSLContext.SetVerify(clientCtx, SSL.SSL_CVERIFY_OPTIONAL, 10);
        SSLContext.SetCertVerifyCallback(clientCtx, replaced);
        SSLContext.SetCertVerifyCallback(clientCtx, clientVerifier);
        SSLContext.SetCertVerifyCallback(serverCtx, serverVerifier);

        using SSL.Connection client = SSL.NewSSL(clientCtx, false);
        using SSL.Connection server = SSL.NewSSL(serverCtx, true);
        SSL.SetVerify(server, SSL.SSL_CVERIFY_REQUIRED, 10);
        ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, BUFFER_SIZE);
        ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, BUFFER_SIZE);
        byte[][] serverCerts = SetServerChain(server);
        byte[] clientCert = SetKeyMaterial(client);

        Memory<byte> clientToServer = new byte[1].AsMemory(0, 0);
        Memory<byte> serverToClient = new byte[1].AsMemory(0, 0);
        bool clientDone = false;
        bool serverDone = false;
        for (int i = 0; i < 10 && !(clientDone && serverDone); i++)
        {
            clientDone = DoHandshake(client, clientBio, ref serverToClient);
            clientToServer = Append(clientToServer, OpenSslByteBufferHandshakeTest.Flush(clientBio));
            serverDone = DoHandshake(server, serverBio, ref clientToServer);
            serverToClient = Append(serverToClient, OpenSslByteBufferHandshakeTest.Flush(serverBio));
        }

        Assert.True(clientDone, "Client handshake did not complete");
        Assert.True(serverDone, "Server handshake did not complete");
        Assert.Equal(0, replaced.Calls);
        Assert.Equal(1, clientVerifier.Calls);
        Assert.Equal(1, serverVerifier.Calls);
        Assert.Equal(client.DangerousGetHandle(), clientVerifier.Connection);
        Assert.Equal(server.DangerousGetHandle(), serverVerifier.Connection);
        Assert.Equal(2, clientVerifier.Chain.Length);
        Assert.Equal(serverCerts[0], clientVerifier.Chain[0]);
        Assert.Equal(serverCerts[1], clientVerifier.Chain[1]);
        Assert.Equal(clientCert, Assert.Single(serverVerifier.Chain));
        Assert.Contains(clientVerifier.Algorithm, new[] { "UNKNOWN", "ECDHE_RSA", "DHE_RSA", "RSA" });
        Assert.Contains(serverVerifier.Algorithm, new[] { "UNKNOWN", "ECDHE_RSA", "DHE_RSA", "RSA" });
    }

    private static byte[][] SetServerChain(SSL.Connection server)
    {
        var root = new CertificateBuilder()
            .Rsa2048()
            .Subject("cn=issuer")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        using var certificate = root.GetCertificate();
        using var key = (AsymmetricAlgorithm)root.GetKeyPair();

        var leaf = new CertificateBuilder()
            .Rsa2048()
            .Subject("cn=localhost")
            .BuildIssuedBy(root);
        return [SetKeyMaterial(server, leaf, root.GetCertificatePEM()), certificate.RawData];
    }

    [Theory]
    [InlineData(10, X509_V_ERR_CERT_REJECTED, X509_V_ERR_CERT_REJECTED)]
    [InlineData(10, X509_V_ERR_CERT_UNTRUSTED, X509_V_ERR_CERT_UNTRUSTED)]
    [InlineData(1, X509_V_ERR_CERT_UNTRUSTED, X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY)]
    [InlineData(0, X509_V_ERR_UNSPECIFIED, X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY)]
    [InlineData(0, X509_V_ERR_CERT_UNTRUSTED, X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY)]
    [InlineData(0, X509_V_ERR_CERT_REVOKED, X509_V_ERR_CERT_REVOKED)]
    public void RejectionPreservesOrTranslatesTheVerifyResult(int depth, int result, int expected)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var verifier = new RecordingVerifier { Result = result };
        if (LibCrypto.BoringSsl)
        {
            // Custom verification records a generic local error. The peer receives the specific alert.
            Assert.Equal(X509_V_ERR_APPLICATION_VERIFICATION,
                RejectHandshake(verifier, depth, useChain: true, expectedAlert: expected));
        }
        else
        {
            Assert.Equal(expected, RejectHandshake(verifier, depth, useChain: true));
        }

        Assert.Equal(1, verifier.Calls);
        Assert.Equal(Math.Min(2, depth), verifier.Chain.Length);
    }

    [Fact]
    public void ClearingVerifierRestoresNativeTrustChecks()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var verifier = new RecordingVerifier { Result = X509_V_OK };
        Assert.Equal(X509_V_ERR_DEPTH_ZERO_SELF_SIGNED_CERT, RejectHandshake(verifier, 10, true));
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public void VerifierExceptionReturnsToTheManagedCaller()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var failure = new InvalidOperationException("verification failed");
        var verifier = new RecordingVerifier { Failure = failure };
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => RejectHandshake(verifier, 10)));
        Assert.Equal(1, verifier.Calls);
    }

    private static int RejectHandshake(RecordingVerifier verifier, int depth, bool clear = false,
        bool useChain = false, int? expectedAlert = null)
    {
        using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        if (expectedAlert.HasValue)
        {
            // TLS 1.2 sends this alert before the change of cipher state.
            SSLContext.SetOptions(clientCtx, SSL.SSL_OP_NO_TLSV1_3);
            SSLContext.SetOptions(serverCtx, SSL.SSL_OP_NO_TLSV1_3);
        }

        SSLContext.SetVerify(clientCtx, SSL.SSL_CVERIFY_OPTIONAL, 10);
        SSLContext.SetCertVerifyCallback(clientCtx, verifier);
        if (clear)
        {
            SSLContext.SetCertVerifyCallback(clientCtx, null);
        }

        using SSL.Connection client = SSL.NewSSL(clientCtx, false);
        using SSL.Connection server = SSL.NewSSL(serverCtx, true);
        SSL.SetVerify(client, SSL.SSL_CVERIFY_IGNORED, depth);
        ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, BUFFER_SIZE);
        ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, BUFFER_SIZE);
        if (useChain)
        {
            SetServerChain(server);
        }
        else
        {
            SetKeyMaterial(server);
        }

        Memory<byte> empty = new byte[1].AsMemory(0, 0);
        Assert.False(DoHandshake(client, clientBio, ref empty));
        Memory<byte> request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
        Assert.False(DoHandshake(server, serverBio, ref request));
        Memory<byte> response = OpenSslByteBufferHandshakeTest.Flush(serverBio);
        int statusResult;
        SSL.BioSetByteBuffer(clientBio, response, response.Length, false);
        try
        {
            int status = SSL.DoHandshake(client);
            Assert.True(status < 0);
            Assert.Equal(1, SSL.GetError(client, status));
            statusResult = (int)LibSsl.Bind<VerifyResult>("SSL_get_verify_result")(client).Value;
        }
        finally
        {
            SSL.BioClearByteBuffer(clientBio);
            SSL.ClearError();
        }

        if (expectedAlert.HasValue)
        {
            var alert = OpenSslByteBufferHandshakeTest.Flush(clientBio);
            int code = LibSsl.Functions.SSL_alert_from_verify_result(new CLong(expectedAlert.Value));
            Assert.Equal(new byte[] { 21, 3, 3, 0, 2, 2, (byte)code }, alert.ToArray());
        }

        return statusResult;
    }
}
