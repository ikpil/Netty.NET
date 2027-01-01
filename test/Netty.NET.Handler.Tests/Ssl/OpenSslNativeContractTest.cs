using System;
using System.Runtime.InteropServices;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslNativeContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int BioRead(IntPtr bio, [Out] byte[] output, int length);

    internal static void AssertBioContent(IntPtr bio, byte[] expected)
    {
        var read = LibCrypto.Bind<BioRead>("BIO_read");
        byte[] actual = new byte[expected.Length + 1];
        Assert.Equal(expected.Length, read(bio, actual, actual.Length));
        Assert.Equal(expected, actual.AsSpan(0, expected.Length).ToArray());
    }

    [Fact]
    public void SelectedBoringSslSupportsPrivateKeyMethod()
    {
        if (LibCrypto.BoringSsl)
        {
            Assert.Null(OpenSsl.UnavailabilityCause());
            Assert.True(OpenSsl.IsBoringSSL());
            Assert.True(OpenSsl.SupportsKeyManagerFactory());
            Assert.True(SslProvider.IsOptionSupported(SslProvider.OPENSSL, OpenSslContextOption.PRIVATE_KEY_METHOD));
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NewSession(SSLContext context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong SetSessionTime(IntPtr session, ulong time);

    [Fact]
    public void BoringSslSessionTimePreservesAll64Bits()
    {
        Assert.SkipUnless(OpenSsl.IsBoringSSL(), "Requires the BoringSSL session ABI.");
        using var context = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        IntPtr session = LibSsl.Bind<NewSession>("SSL_SESSION_new")(context);
        Assert.NotEqual(IntPtr.Zero, session);
        try
        {
            const long time = (1L << 32) + 123;
            Assert.Equal((ulong)time, LibSsl.Bind<SetSessionTime>("SSL_SESSION_set_time")(session, time));
            Assert.Equal(time, LibSsl.Functions.SSL_SESSION_get_time(session));
        }
        finally
        {
            SSLSession.Free(session);
        }
    }

    [Fact]
    public void MemoryBioWritesRequestedBytes()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        IntPtr bio = SSL.NewMemBIO();
        try
        {
            byte[] bytes = [1, 2, 3, 4];
            Assert.Equal(bytes.Length, SSL.BioWrite(bio, bytes, bytes.Length));
            AssertBioContent(bio, bytes);
            Assert.Equal(2, SSL.BioWrite(bio, bytes, 2));
            AssertBioContent(bio, [1, 2]);
        }
        finally
        {
            SSL.FreeBIO(bio);
        }
    }

    [Fact]
    public void MemoryBioChecksArgumentsInNativeOrder()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        SSL.FreeBIO(IntPtr.Zero);
        Assert.Equal("bioAddress", Assert.Throws<ArgumentNullException>(
            () => SSL.BioWrite(IntPtr.Zero, default, -1)).ParamName);

        IntPtr bio = SSL.NewMemBIO();
        try
        {
            Assert.Equal("wbufAddress", Assert.Throws<ArgumentNullException>(
                () => SSL.BioWrite(bio, default, -1)).ParamName);
            Assert.Throws<ArgumentException>(() => SSL.BioWrite(bio, new byte[1], -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SSL.BioWrite(bio, new byte[1], 2));
            Assert.Equal(0, SSL.BioWrite(bio, new byte[1], 0));
        }
        finally
        {
            SSL.FreeBIO(bio);
        }
    }

    [Fact]
    public void VersionMatchesLibraryString()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        int version = SSL.Version();
        string text = SSL.VersionString();
        if (LibCrypto.BoringSsl)
        {
            Assert.Equal(0x1010107f, version);
            Assert.Equal("BoringSSL", text);
            return;
        }

        Assert.Equal(3, version >> 28);
        Assert.StartsWith($"OpenSSL 3.{(version >> 20) & 0xff}.{(version >> 4) & 0xff}", text);
    }

    [Fact]
    public void EmptyErrorQueueUsesNativeErrorString()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        SSL.ClearError();
        Assert.Equal(0, SSL.GetLastErrorNumber());
        Assert.StartsWith("error:00000000:", SSL.GetErrorString(0));
        Assert.Equal(SSL.GetErrorString(0), SSL.GetLastError());
        Assert.NotEqual(SSL.GetErrorString(0), SSL.GetErrorString(1));
    }
}
