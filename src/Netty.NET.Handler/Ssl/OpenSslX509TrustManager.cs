using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

// Adapt the trust policy and validation delegate used by SslContextBuilder to the native engine.
internal sealed class OpenSslX509TrustManager : IX509ExtendedTrustManager
{
    private readonly X509ChainPolicy _policy;
    private readonly RemoteCertificateValidationCallback _callback;
    private readonly string _targetHost;

    internal OpenSslX509TrustManager(X509ChainPolicy policy, RemoteCertificateValidationCallback callback,
        string targetHost)
    {
        _policy = policy.Clone();
        _callback = callback;
        _targetHost = targetHost;
    }

    public X509Certificate2[] GetAcceptedIssuers()
    {
        if (_policy.TrustMode != X509ChainTrustMode.CustomRootTrust)
        {
            return Array.Empty<X509Certificate2>();
        }

        var issuers = new X509Certificate2[_policy.CustomTrustStore.Count];
        _policy.CustomTrustStore.CopyTo(issuers, 0);
        return issuers;
    }

    public void CheckClientTrusted(X509Certificate2[] chain, string authType)
    {
        CheckClientTrusted(chain, authType, null);
    }

    public void CheckServerTrusted(X509Certificate2[] chain, string authType)
    {
        CheckServerTrusted(chain, authType, null);
    }

    public void CheckClientTrusted(X509Certificate2[] chain, string authType, SSL.Connection engine)
    {
        CheckTrusted(chain, engine, false);
    }

    public void CheckServerTrusted(X509Certificate2[] chain, string authType, SSL.Connection engine)
    {
        CheckTrusted(chain, engine, true);
    }

    private void CheckTrusted(X509Certificate2[] peerCerts, SSL.Connection engine, bool serverCertificate)
    {
        if (peerCerts.Length == 0)
        {
            throw new CryptographicException("Missing peer certificate");
        }

        using var chain = new X509Chain();
        chain.ChainPolicy = _policy.Clone();
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(serverCertificate
            ? "1.3.6.1.5.5.7.3.1"
            : "1.3.6.1.5.5.7.3.2"));
        for (int i = 1; i < peerCerts.Length; i++)
        {
            chain.ChainPolicy.ExtraStore.Add(peerCerts[i]);
        }

        X509Certificate2 leaf = peerCerts[0];
        var errors = chain.Build(leaf) ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateChainErrors;
        if (serverCertificate)
        {
            // A shared context can create engines for different peers.
            string algorithm = engine?.EndpointIdentificationAlgorithm;
            bool verifyHost = algorithm == null ? _targetHost != null : algorithm.Length != 0;
            // The requested DNS name can differ from the transport peer (for example, an IP address).
            string host = engine?.Session.PeerHost;
            if (verifyHost && engine?.ExtendedSession?.GetRequestedServerNames() is { Count: > 0 } names)
            {
                host = names[0].AsciiName ?? host;
            }

            if (string.IsNullOrEmpty(host))
            {
                host = engine == null ? _targetHost : SSL.GetSniHostname(engine) ?? _targetHost;
            }

            if (verifyHost && (string.IsNullOrEmpty(host) || !leaf.MatchesHostname(host)))
            {
                errors |= SslPolicyErrors.RemoteCertificateNameMismatch;
            }
        }

        if (_callback != null)
        {
            if (!_callback(engine, leaf, chain, errors))
            {
                throw new CryptographicException("Certificate not trusted");
            }

            return;
        }

        if (errors == SslPolicyErrors.RemoteCertificateChainErrors &&
            (SslContext.TryAlternateTrustAnchor(chain, leaf) || SslContext.OnlyTrustAnchorsExpired(chain, _policy)))
        {
            return;
        }

        if (errors == SslPolicyErrors.None)
        {
            return;
        }

        foreach (X509ChainElement element in chain.ChainElements)
        {
            foreach (var status in element.ChainElementStatus)
            {
                if ((status.Status & X509ChainStatusFlags.Revoked) != 0)
                {
                    throw new CertPathValidatorException(CertPathValidatorException.BasicReason.Revoked);
                }

                if ((status.Status & X509ChainStatusFlags.NotTimeValid) != 0)
                {
                    DateTime time = chain.ChainPolicy.VerificationTimeIgnored
                        ? DateTime.Now
                        : chain.ChainPolicy.VerificationTime;
                    throw new CertPathValidatorException(time.ToUniversalTime() < element.Certificate.NotBefore.ToUniversalTime()
                        ? CertPathValidatorException.BasicReason.NotYetValid
                        : CertPathValidatorException.BasicReason.Expired);
                }
            }
        }

        throw new CryptographicException(errors.ToString());
    }
}
