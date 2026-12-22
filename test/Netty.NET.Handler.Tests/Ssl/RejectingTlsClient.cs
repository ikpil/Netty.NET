using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using CertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;
using TcpClient = System.Net.Sockets.TcpClient;

namespace Netty.NET.Handler.Tests.Ssl;

internal sealed class RejectingTlsClient : DefaultTlsClient, TlsAuthentication
{
    private readonly X509Certificate2 expected;

    private RejectingTlsClient(X509Certificate2 expected) : base(new BcTlsCrypto())
    {
        this.expected = expected;
    }

    internal static async Task ConnectAsync(IPEndPoint address, X509Certificate2 expected, CancellationToken token)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(address, token);
        using var cancellation = token.Register(client.Dispose);
        var protocol = new TlsClientProtocol(client.GetStream());
        var peer = new RejectingTlsClient(expected);
        var failure = Assert.Throws<TlsFatalAlert>(() => protocol.Connect(peer));
        Assert.Equal(AlertDescription.bad_certificate, failure.AlertDescription);
    }

    public override TlsAuthentication GetAuthentication()
    {
        return this;
    }

    public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
    {
        Assert.Equal(expected.RawData, serverCertificate.Certificate.GetCertificateAt(0).GetEncoded());
        throw new TlsFatalAlert(AlertDescription.bad_certificate);
    }

    public TlsCredentials GetClientCredentials(CertificateRequest request)
    {
        return null;
    }
}
