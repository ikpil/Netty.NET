using System;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal sealed class CertificateVerifierTask : SSLTask
{
    private readonly byte[][] _chain;
    private readonly string _auth;
    private readonly CertificateVerifier _verifier;
    private readonly int _count;

    internal CertificateVerifierTask(SSL.Connection ssl, byte[][] chain, string auth, CertificateVerifier verifier,
        int count) : base(ssl)
    {
        _chain = chain;
        _auth = auth;
        _verifier = verifier;
        _count = count;
    }

    protected override void RunTask(SSL.Connection ssl, Action<int> taskCallback)
    {
        taskCallback(Verify(ssl.DangerousGetHandle(), _chain, _auth, _verifier, _count));
    }

    internal static int Verify(IntPtr ssl, byte[][] chain, string auth, CertificateVerifier verifier, int count)
    {
        int result = verifier.Verify(ssl, chain, auth);
        if ((result == CertificateVerifier.X509_V_ERR_UNSPECIFIED || result == CertificateVerifier.X509_V_ERR_CERT_UNTRUSTED)
            && chain.Length < count)
        {
            return CertificateVerifier.X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY;
        }

        return result;
    }
}
