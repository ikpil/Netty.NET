using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal interface IX509KeyManager
{
    string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers);

    string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers);

    X509Certificate2[] GetCertificateChain(string alias);

    // Either a managed AsymmetricAlgorithm or an OpenSslPrivateKey.
    object GetPrivateKey(string alias);
}

internal interface IX509ExtendedKeyManager : IX509KeyManager
{
    string ChooseEngineClientAlias(string[] keyTypes, X500DistinguishedName[] issuers, SSL.Connection engine);

    string ChooseEngineServerAlias(string keyType, X500DistinguishedName[] issuers, SSL.Connection engine);
}
