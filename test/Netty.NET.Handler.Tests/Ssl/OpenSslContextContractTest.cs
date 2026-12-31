using System;
using System.Runtime.InteropServices;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

// Native state checks for the backend selected by sslcontext.c.
public class OpenSslContextContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ushort GetProtocol(SSLContext ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetMethod(SSLContext ctx);

    [Theory]
    [InlineData(SSL.SSL_MODE_CLIENT, "TLS_client_method")]
    [InlineData(SSL.SSL_MODE_SERVER, "TLS_server_method")]
    [InlineData(SSL.SSL_MODE_COMBINED, "TLS_method")]
    public void MakeInitializesContext(int mode, string method)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, mode);
        try
        {
            IntPtr native = SSLContext.GetSslCtx(ctx);
            Assert.NotEqual(IntPtr.Zero, native);
            if (LibCrypto.BoringSsl)
            {
                Assert.Equal(0x0301, LibSsl.Bind<GetProtocol>("SSL_CTX_get_min_proto_version")(ctx));
                Assert.Equal(0x0304, LibSsl.Bind<GetProtocol>("SSL_CTX_get_max_proto_version")(ctx));
            }
            else
            {
                var getMethod = LibSsl.Bind<GetMethod>("SSL_CTX_get_ssl_method");
                Assert.Equal(LibSsl.Bind<LibSsl.Method>(method)(), getMethod(ctx));
            }

            int options = SSLContext.GetOptions(ctx);
            Assert.Equal(LibCrypto.BoringSsl ? 0 : 0x30000, options & 0x30000);
            Assert.Equal(0, options & 0x40004);
            Assert.Equal(LibCrypto.BoringSsl ? 0 : 0x14, SSLContext.GetMode(ctx) & 0x14);
            Assert.Equal(256, SSLContext.GetSessionCacheSize(ctx));
            Assert.Equal(0, SSLContext.GetSessionCacheMode(ctx));
            Assert.Equal(14400, SSLContext.GetSessionCacheTimeout(ctx));

            IntPtr data = LibSsl.Functions.SSL_CTX_get_ex_data(native, SSLContext.AppData.ContextIndex);
            Assert.NotEqual(IntPtr.Zero, data);
            var state = Assert.IsType<SSLContext.ContextState>(GCHandle.FromIntPtr(data).Target);
            Assert.Equal(mode, state.Mode);
            Assert.Equal(SSL.SSL_PROTOCOL_ALL, state.Protocol);
            Assert.Equal(100, state.VerifyDepth);
            Assert.Equal(0, state.VerifyMode);
            Assert.Equal("4525BD71FBA595B102D9989CF5F6267897ADD4B5", Convert.ToHexString(state.ContextId));
        }
        finally
        {
            Assert.Equal(0, SSLContext.Free(ctx));
        }

        Assert.True(ctx.IsClosed);
        Assert.Throws<ObjectDisposedException>(() => SSLContext.GetOptions(ctx));
        Assert.Throws<ObjectDisposedException>(() => SSLContext.GetSslCtx(ctx));
    }

    [Theory]
    [InlineData(SSL.SSL_PROTOCOL_TLSV1, 0x1a000000)]
    [InlineData(SSL.SSL_PROTOCOL_TLSV1_1, 0x0e000000)]
    [InlineData(SSL.SSL_PROTOCOL_TLSV1_2, 0x16000000)]
    [InlineData(SSL.SSL_PROTOCOL_TLSV1_3, 0x1e000000)]
    public void MakeAppliesProtocolMask(int protocol, int disabled)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext baseline = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_COMBINED);
        using SSLContext ctx = SSLContext.Make(protocol, SSL.SSL_MODE_COMBINED);

        if (LibCrypto.BoringSsl)
        {
            disabled &= ~0x02000000; // SSL_OP_NO_SSLv3 is zero.
        }

        Assert.Equal(SSLContext.GetOptions(baseline) | disabled, SSLContext.GetOptions(ctx));
    }

    [Fact]
    public void FreeChecksNull()
    {
        Assert.Throws<ArgumentNullException>(() => SSLContext.Free(null));
    }
}
