using System;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Tests.Ssl;

public class PssClientTrustManagerTest
{
    [Fact]
    public void OnlyAcceptsTheClientUnderTheConfiguredTrustAnchor()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS uses the OpenSSL test trust manager.");

        var file = ResourcesUtil.GetFile(GetType(), "rsapss-ca-cert.cert");
        using var client = X509CertificateLoader.LoadPkcs12FromFile(
                ResourcesUtil.GetFile(GetType(), "rsaValidation-user-certs.p12").FullName, "password");
        var validate = PssClientTrustManager.Create(file);
        const SslPolicyErrors chainError = SslPolicyErrors.RemoteCertificateChainErrors;

        Assert.True(validate(this, client, null, chainError));
        Assert.False(validate(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.False(validate(this, client, null, chainError | SslPolicyErrors.RemoteCertificateNameMismatch));

        var wrongAnchor = PssClientTrustManager.Create(ResourcesUtil.GetFile(GetType(), "mutual_auth_ca.pem"));
        Assert.False(wrongAnchor(this, client, null, chainError));
    }
}
