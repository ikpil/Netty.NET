using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal interface IX509TrustManager
{
    void CheckClientTrusted(X509Certificate2[] chain, string authType);

    void CheckServerTrusted(X509Certificate2[] chain, string authType);

    X509Certificate2[] GetAcceptedIssuers();
}

internal interface IX509ExtendedTrustManager : IX509TrustManager
{
    void CheckClientTrusted(X509Certificate2[] chain, string authType, SSL.Connection engine);

    void CheckServerTrusted(X509Certificate2[] chain, string authType, SSL.Connection engine);
}
