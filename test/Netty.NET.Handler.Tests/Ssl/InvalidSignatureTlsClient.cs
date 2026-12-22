using System;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using CertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;

namespace Netty.NET.Handler.Tests.Ssl;

// SslStream has no equivalent of OpenSslPrivateKeyMethod.sign for a test client.
internal sealed class InvalidSignatureTlsClient : DefaultTlsClient, TlsAuthentication, TlsCredentialedSigner
{
    private readonly TlsClientProtocol protocol = new();
    private readonly byte[] serverCertificate;
    private readonly byte[] clientCertificate;
    private readonly int cipherSuite;

    internal InvalidSignatureTlsClient(X509Certificate2 serverCertificate, int cipherSuite,
                                       X509Certificate2 clientCertificate = null) : base(new BcTlsCrypto())
    {
        this.serverCertificate = serverCertificate.RawData;
        this.clientCertificate = (clientCertificate ?? serverCertificate).RawData;
        this.cipherSuite = cipherSuite;
        protocol.Connect(this);
    }

    internal bool Signed { get; private set; }

    protected override ProtocolVersion[] GetSupportedVersions()
    {
        return new[] { ProtocolVersion.TLSv13 };
    }

    protected override int[] GetSupportedCipherSuites()
    {
        return new[] { cipherSuite };
    }

    public override TlsAuthentication GetAuthentication()
    {
        return this;
    }

    public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
    {
        Assert.Equal(this.serverCertificate, serverCertificate.Certificate.GetCertificateAt(0).GetEncoded());
    }

    public TlsCredentials GetClientCredentials(CertificateRequest request)
    {
        return this;
    }

    public Certificate Certificate => new Certificate(Array.Empty<byte>(),
            new[] { new CertificateEntry(Crypto.CreateCertificate(clientCertificate), null) });

    public SignatureAndHashAlgorithm SignatureAndHashAlgorithm => SignatureAndHashAlgorithm.rsa_pss_rsae_sha256;

    public TlsStreamSigner GetStreamSigner()
    {
        return null;
    }

    public byte[] GenerateRawSignature(byte[] hash)
    {
        Signed = true;
        byte[] signature = new byte[256];
        Random.Shared.NextBytes(signature);
        return signature;
    }

    internal byte[] ReadOutput()
    {
        byte[] output = new byte[protocol.GetAvailableOutputBytes()];
        Assert.Equal(output.Length, protocol.ReadOutput(output, 0, output.Length));
        return output;
    }

    internal bool WrapAll(ByteBuf dst)
    {
        dst.WriteBytes(ReadOutput().AsSpan());
        return protocol.IsConnected;
    }

    internal void UnwrapAll(ByteBuf src)
    {
        byte[] input = new byte[src.ReadableBytes()];
        src.ReadBytes(input.AsSpan());
        protocol.OfferInput(input);
    }
}
