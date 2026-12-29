using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslNativeContractTest
{
    [Fact]
    public void VersionMatchesLibraryString()
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        int version = SSL.Version();
        string text = SSL.VersionString();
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
