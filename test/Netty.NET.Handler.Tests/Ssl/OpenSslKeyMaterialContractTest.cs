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

    [Fact]
    public void ParsePrivateKeyResetsBioAndReleasesKey()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        SSL.FreePrivateKey(null);
        Assert.Throws<ArgumentNullException>(() => SSL.ParsePrivateKey(IntPtr.Zero, null));
        using RSA rsa = RSA.Create(2048);
        using SSL.PrivateKey key = ParseKey(rsa.ExportPkcs8PrivateKeyPem(), null);
        Assert.False(key.IsInvalid);
        SSL.FreePrivateKey(key);
        Assert.True(key.IsClosed);
    }

    [Fact]
    public void EncryptedKeyUsesJniPasswordBytesAndClearsErrors()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        // Java modified UTF-8 encodes NUL and each half of a surrogate pair separately.
        const string password = "a\0\u00e9\ud83d\ude00";
        byte[] encoded = [0x61, 0xc0, 0x80, 0xc3, 0xa9, 0xed, 0xa0, 0xbd, 0xed, 0xb8, 0x80];
        using RSA rsa = RSA.Create(2048);
        var parameters = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000);
        string pem = rsa.ExportEncryptedPkcs8PrivateKeyPem(encoded, parameters);

        foreach (string invalid in new string[] { null, "wrong" })
        {
            var error = Assert.Throws<InvalidOperationException>(() => ParseKey(pem, invalid));
            Assert.StartsWith("Unable to load certificate key (", error.Message);
            Assert.Equal(0, SSL.GetLastErrorNumber());
        }

        using SSL.PrivateKey key = ParseKey(pem, password);
        Assert.False(key.IsInvalid);
    }

    private static SSL.PrivateKey ParseKey(string pem, string password)
    {
        const int BIO_CTRL_PENDING = 10;
        IntPtr bio = SSL.NewMemBIO();
        byte[] bytes = Encoding.ASCII.GetBytes(pem + "\ntrailing data");
        try
        {
            Assert.Equal(bytes.Length, SSL.BioWrite(bio, bytes, bytes.Length));
            try
            {
                return SSL.ParsePrivateKey(bio, password);
            }
            finally
            {
                Assert.Equal(0, LibCrypto.Functions.BIO_ctrl(bio, BIO_CTRL_PENDING, default, IntPtr.Zero).Value);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            SSL.FreeBIO(bio);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate CLong GetChain(SSL.Connection ssl, int command, CLong value, out IntPtr chain);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StackSize(IntPtr chain);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr StackValue(IntPtr chain, int index);

    [Fact]
    public void RepeatedSetKeyMaterialReplacesTheChainAndRetainsCertificates()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSL.Connection ssl = SSL.NewSSL(ctx, true);
        using RSA rsa = RSA.Create(2048);
        string first = CertificatePem(rsa, "first");
        string second = CertificatePem(rsa, "second");
        string third = CertificatePem(rsa, "third");
        using SSL.X509Chain chain = ParseChain(first + second + third);
        using SSL.PrivateKey key = ParseKey(rsa.ExportPkcs8PrivateKeyPem(), null);

        SSL.SetKeyMaterial(ssl, chain, key);
        SSL.SetKeyMaterial(ssl, chain, key);
        SSL.FreeX509Chain(chain);
        SSL.FreePrivateKey(key);

        const int SSL_CTRL_GET_CHAIN_CERTS = 115;
        var getChain = LibSsl.Bind<GetChain>("SSL_ctrl");
        var size = LibCrypto.Bind<StackSize>("OPENSSL_sk_num");
        var value = LibCrypto.Bind<StackValue>("OPENSSL_sk_value");
        var compare = LibCrypto.Bind<CompareCertificates>("X509_cmp");
        Assert.Equal(1, getChain(ssl, SSL_CTRL_GET_CHAIN_CERTS, default, out IntPtr installed).Value);
        Assert.Equal(2, size(installed));
        using SSL.X509Chain expected = ParseChain(second + third);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(0, compare(value(installed, i), LibCrypto.Functions.OPENSSL_sk_value(expected, i)));
        }

        Assert.Equal(1, LibSsl.Functions.SSL_check_private_key(ssl));
        using SSL.X509Chain leaf = ParseChain(first);
        SSL.SetKeyMaterial(ssl, leaf, null);
        Assert.Equal(1, getChain(ssl, SSL_CTRL_GET_CHAIN_CERTS, default, out installed).Value);
        Assert.Equal(IntPtr.Zero, installed);
    }

    [Fact]
    public void SetKeyMaterialRejectsMissingCertificatesAndMismatchedKeys()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSL.Connection ssl = SSL.NewSSL(ctx, true);
        Assert.Throws<ArgumentNullException>(() => SSL.SetKeyMaterial(null, null, null));
        Assert.Throws<ArgumentNullException>(() => SSL.SetKeyMaterial(ssl, null, null));
        using SSL.X509Chain empty = ParseChain("no PEM header");
        var missing = Assert.Throws<InvalidOperationException>(() => SSL.SetKeyMaterial(ssl, empty, null));
        Assert.StartsWith("Error setting certificate (", missing.Message);
        Assert.Equal(0, SSL.GetLastErrorNumber());

        using RSA first = RSA.Create(2048);
        using RSA second = RSA.Create(2048);
        using SSL.X509Chain chain = ParseChain(CertificatePem(first, "first"));
        using SSL.PrivateKey wrong = ParseKey(second.ExportPkcs8PrivateKeyPem(), null);
        var mismatch = Assert.Throws<InvalidOperationException>(() => SSL.SetKeyMaterial(ssl, chain, wrong));
        Assert.StartsWith("Error setting private key (", mismatch.Message);
        Assert.Equal(0, SSL.GetLastErrorNumber());
        Assert.False(chain.IsClosed);
        Assert.False(wrong.IsClosed);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CheckPrivateKey(IntPtr certificate, IntPtr key);

#pragma warning disable CS0618 // Exercise the deprecated tcnative client certificate callback contract.
    [Fact]
    public void ClientSideReturnsOwnedLeafAndKeyAndAppendsOnlyIntermediates()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        using RSA rsa = RSA.Create(2048);
        string leaf = CertificatePem(rsa, "leaf");
        string issuer = CertificatePem(rsa, "issuer");
        using SSL.X509Chain chain = ParseChain(leaf + issuer);
        using SSL.PrivateKey key = ParseKey(rsa.ExportPkcs8PrivateKeyPem(), null);
        using SSL.X509Chain expected = ParseChain(leaf + issuer);
        IntPtr certOut = IntPtr.Zero;
        IntPtr keyOut = IntPtr.Zero;
        try
        {
            SSL.SetKeyMaterialClientSide(ssl, ref certOut, ref keyOut, chain, key);
            Assert.NotEqual(IntPtr.Zero, certOut);
            Assert.NotEqual(IntPtr.Zero, keyOut);
            SSL.FreeX509Chain(chain);
            SSL.FreePrivateKey(key);

            var compare = LibCrypto.Bind<CompareCertificates>("X509_cmp");
            var getChain = LibSsl.Bind<GetChain>("SSL_ctrl");
            Assert.Equal(1, getChain(ssl, 115, default, out IntPtr installed).Value);
            Assert.Equal(1, LibCrypto.Bind<StackSize>("OPENSSL_sk_num")(installed));
            IntPtr extra = LibCrypto.Bind<StackValue>("OPENSSL_sk_value")(installed, 0);
            Assert.Equal(0, compare(certOut, LibCrypto.Functions.OPENSSL_sk_value(expected, 0)));
            Assert.Equal(0, compare(extra, LibCrypto.Functions.OPENSSL_sk_value(expected, 1)));
            Assert.Equal(1, LibCrypto.Bind<CheckPrivateKey>("X509_check_private_key")(certOut, keyOut));
        }
        finally
        {
            LibCrypto.Functions.X509_free(certOut);
            LibCrypto.Functions.EVP_PKEY_free(keyOut);
        }
    }

    [Fact]
    public void MissingClientMaterialLeavesOutputPointersUntouched()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        using RSA rsa = RSA.Create(2048);
        using SSL.PrivateKey key = ParseKey(rsa.ExportPkcs8PrivateKeyPem(), null);
        using SSL.X509Chain empty = ParseChain("no certificates");
        IntPtr certOut = new IntPtr(1);
        IntPtr keyOut = new IntPtr(2);

        Assert.Throws<ArgumentNullException>(() =>
            SSL.SetKeyMaterialClientSide(null, ref certOut, ref keyOut, null, null));
        SSL.SetKeyMaterialClientSide(ssl, ref certOut, ref keyOut, null, key);
        SSL.SetKeyMaterialClientSide(ssl, ref certOut, ref keyOut, empty, null);
        SSL.SetKeyMaterialClientSide(ssl, ref certOut, ref keyOut, empty, key);
        Assert.Equal(new IntPtr(1), certOut);
        Assert.Equal(new IntPtr(2), keyOut);
    }
#pragma warning restore CS0618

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
