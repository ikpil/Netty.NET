using System;
using System.Runtime.InteropServices;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslVerifyContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ContextSetting(SSLContext ctx);

    [Theory]
    [InlineData(SSL.SSL_CVERIFY_NONE, 0)]
    [InlineData(SSL.SSL_CVERIFY_OPTIONAL, 1)]
    [InlineData(SSL.SSL_CVERIFY_REQUIRED, 3)]
    [InlineData(999, 3)]
    public void VerifyModeAndDepthAreCopiedThenUpdatedIndependently(int level, int expected)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var contextMode = LibSsl.Bind<ContextSetting>("SSL_CTX_get_verify_mode");
        var contextDepth = LibSsl.Bind<ContextSetting>("SSL_CTX_get_verify_depth");
        var mode = LibSsl.Bind<LibSsl.SslOperation>("SSL_get_verify_mode");
        var depth = LibSsl.Bind<LibSsl.SslOperation>("SSL_get_verify_depth");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        SSLContext.SetVerify(ctx, level, -1);
        Assert.Equal(100, contextDepth(ctx));
        SSLContext.SetVerify(ctx, SSL.SSL_CVERIFY_IGNORED, 10);
        Assert.Equal(expected, contextMode(ctx));
        Assert.Equal(10, contextDepth(ctx));

        using SSL.Connection ssl = SSL.NewSSL(ctx, true);
        SSLContext.SetVerify(ctx, SSL.SSL_CVERIFY_NONE, 5);
        Assert.Equal(expected, mode(ssl));
        Assert.Equal(10, depth(ssl));

        SSL.SetVerify(ssl, SSL.SSL_CVERIFY_IGNORED, 0);
        Assert.Equal(expected, mode(ssl));
        Assert.Equal(0, depth(ssl));
        SSL.SetVerify(ssl, SSL.SSL_CVERIFY_REQUIRED, -1);
        Assert.Equal(3, mode(ssl));
        Assert.Equal(0, depth(ssl));
        Assert.Equal(0, contextMode(ctx));
        Assert.Equal(5, contextDepth(ctx));
    }
}
