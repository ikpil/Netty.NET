using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal interface IOpenSslKeyManagerFactory
{
    SslStreamCertificateContext Factory { get; }
}

// BCL selection callbacks return a certificate instead of a KeyManager alias.
// Keep the selected key local to this handshake, even when a context is shared.
internal sealed class OpenSslKeyManager : ICertificateCallback
{
    private readonly SslStreamCertificateContext _factory;
    private readonly ServerCertificateSelectionCallback _server;
    private readonly LocalCertificateSelectionCallback _client;

    internal IOpenSslKeyManagerFactory OpenSslFactory { get; }

    private OpenSslKeyManager(SslStreamCertificateContext factory, ServerCertificateSelectionCallback server,
        LocalCertificateSelectionCallback client, IOpenSslKeyManagerFactory openSslFactory)
    {
        OpenSslFactory = openSslFactory;
        _factory = factory;
        _server = server;
        _client = client;
    }

    internal static OpenSslKeyManager Create(SslStreamCertificateContext factory,
        ServerCertificateSelectionCallback server, LocalCertificateSelectionCallback client,
        IOpenSslKeyManagerFactory openSslFactory)
    {
        return factory == null && server == null && client == null && openSslFactory == null
            ? null
            : new OpenSslKeyManager(factory, server, client, openSslFactory);
    }

    public void Handle(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] principals)
    {
        if (ssl == null || ssl.IsClosed)
        {
            return;
        }

        try
        {
            X509Certificate2 certificate = SelectCertificate(ssl, principals);
            if (certificate == null)
            {
                if (_client != null)
                {
                    return;
                }

                throw new CryptographicException("The server did not select a certificate.");
            }

            using AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey()
                ?? certificate.GetECDsaPrivateKey()
                ?? throw new CryptographicException("An RSA or ECDSA private key is required.");
            X509Certificate2[] chain = _factory == null ? [certificate] : [certificate, .. _factory.IntermediateCertificates];
            var provider = ReferenceCountedOpenSslContext.ProviderFor(
                OpenSslFactory, new SingleKeyManager(chain, key), null);
            try
            {
                var manager = new OpenSslKeyMaterialManager(provider, false);
                if (ssl.State.Context.Mode == SSL.SSL_MODE_SERVER)
                {
                    new OpenSslServerCertificateCallback(manager).Handle(ssl, keyTypeBytes, principals);
                }
                else
                {
                    new OpenSslClientCertificateCallback(manager).Handle(ssl, keyTypeBytes, principals);
                }
            }
            finally
            {
                provider.Destroy();
            }
        }
        catch (Exception cause)
        {
            ssl.State.CallbackFailure = cause;
            throw;
        }
    }

    private X509Certificate2 SelectCertificate(SSL.Connection ssl, byte[][] principals)
    {
        if (_factory != null)
        {
            return _factory.TargetCertificate;
        }

        if (_server != null)
        {
            return (X509Certificate2)_server(ssl, SSL.GetSniHostname(ssl));
        }

        byte[] der = SSL.GetPeerCertificate(ssl);
        using var peer = der == null ? null : X509CertificateLoader.LoadCertificate(der);
        string[] issuers = principals == null ? [] : Array.ConvertAll(principals, p => new X500DistinguishedName(p).Name);
        return (X509Certificate2)_client(ssl, ssl.Session.PeerHost, new X509CertificateCollection(), peer, issuers);
    }
}
