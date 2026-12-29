using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslKeyMaterialContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CompareCertificates(IntPtr first, IntPtr second);

    [Fact]
    public void ParseX509ChainPreservesOrderAndOwnsAllCertificates()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        using RSA key = RSA.Create(2048);
        string first = CertificatePem(key, "first");
        string second = CertificatePem(key, "second");
        using SSL.X509Chain chain = ParseChain(first + "\n" + second);
        using SSL.X509Chain leaf = ParseChain(first);
        using SSL.X509Chain issuer = ParseChain(second);
        var compare = LibCrypto.Bind<CompareCertificates>("X509_cmp");
        var value = LibCrypto.Functions.OPENSSL_sk_value;

        Assert.Equal(2, LibCrypto.Functions.OPENSSL_sk_num(chain));
        Assert.Equal(0, compare(value(chain, 0), value(leaf, 0)));
        Assert.Equal(0, compare(value(chain, 1), value(issuer, 0)));
        Assert.NotEqual(0, compare(value(chain, 0), value(chain, 1)));
        Assert.Equal(0, SSL.GetLastErrorNumber());

        SSL.FreeX509Chain(chain);
        Assert.True(chain.IsClosed);
    }

    [Fact]
    public void ParseX509ChainDistinguishesEndOfInputFromMalformedPem()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        SSL.FreeX509Chain(null);
        Assert.Throws<ArgumentNullException>(() => SSL.ParseX509Chain(IntPtr.Zero));
        using SSL.X509Chain empty = ParseChain("no PEM header");
        Assert.Equal(0, LibCrypto.Functions.OPENSSL_sk_num(empty));
        Assert.Equal(0, SSL.GetLastErrorNumber());

        using RSA key = RSA.Create(2048);
        string malformed = CertificatePem(key, "first") + "\n-----BEGIN CERTIFICATE-----\n!\n-----END CERTIFICATE-----\n";
        var error = Assert.Throws<InvalidOperationException>(() => ParseChain(malformed));
        Assert.StartsWith("Invalid format (", error.Message);
        Assert.Equal(0, SSL.GetLastErrorNumber());
    }

    private static string CertificatePem(RSA key, string name)
    {
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        return cert.ExportCertificatePem() + "\n";
    }

    private static SSL.X509Chain ParseChain(string pem)
    {
        IntPtr bio = SSL.NewMemBIO();
        try
        {
            byte[] bytes = Encoding.ASCII.GetBytes(pem);
            Assert.Equal(bytes.Length, SSL.BioWrite(bio, bytes, bytes.Length));
            return SSL.ParseX509Chain(bio);
        }
        finally
        {
            SSL.FreeBIO(bio);
        }
    }
}
