using System;
using System.Runtime.InteropServices;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslConnectionContractTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetBio(SSL.Connection ssl, IntPtr input, IntPtr output);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewSslCopiesVerificationStateAndSelectsRole(bool server)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_COMBINED);
        var isServer = LibSsl.Bind<LibSsl.SslOperation>("SSL_is_server");
        SSL.Connection ssl = SSL.NewSSL(ctx, server);
        try
        {
            Assert.Equal(server ? 1 : 0, isServer(ssl));
            Assert.Equal(1, SSL.IsInInit(ssl));
            Assert.Equal(0, SSL.GetHandshakeCount(ssl));

            IntPtr data = LibSsl.Functions.SSL_get_ex_data(ssl.DangerousGetHandle(), SSLContext.AppData.SslIndex);
            var state = Assert.IsType<SSL.SslState>(GCHandle.FromIntPtr(data).Target);
            Assert.Same(ctx.State, state.Context);

            ctx.State.VerifyDepth = 12;
            ctx.State.VerifyMode = 1;
            Assert.Equal(100, state.VerifyDepth);
            Assert.Equal(0, state.VerifyMode);
        }
        finally
        {
            SSL.FreeSSL(ssl);
        }

        Assert.True(ssl.IsClosed);
        Assert.Throws<ObjectDisposedException>(() => SSL.GetHandshakeCount(ssl));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandshakeStartIsCountedOnceAcrossRetries(bool server)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        int mode = server ? SSL.SSL_MODE_SERVER : SSL.SSL_MODE_CLIENT;
        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, mode);
        using SSL.Connection ssl = SSL.NewSSL(ctx, server);
        AttachMemoryBios(ssl);

        for (int i = 0; i < 2; i++)
        {
            SSL.ClearError();
            int result = SSL.DoHandshake(ssl);
            int error = SSL.GetError(ssl, result);
            Assert.True(error == SSL.SSL_ERROR_WANT_READ || error == SSL.SSL_ERROR_WANT_WRITE,
                $"Handshake returned {result}, error {error}");
            Assert.Equal(1, SSL.GetHandshakeCount(ssl));
            Assert.Equal(1, SSL.IsInInit(ssl));
        }
    }

    [Fact]
    public void ConnectionRetainsContextUntilReleased()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        SSLContext.Free(ctx);
        Assert.Equal(1, SSL.IsInInit(ssl));
        SSL.FreeSSL(ssl);
        Assert.True(ctx.IsClosed);
        Assert.Throws<ObjectDisposedException>(() => SSL.NewSSL(ctx, false));
    }

    [Fact]
    public void NullHandlesAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => SSL.NewSSL(null, false));
        Assert.Throws<ArgumentNullException>(() => SSL.FreeSSL(null));
        Assert.Throws<ArgumentNullException>(() => SSL.GetHandshakeCount(null));
        Assert.Throws<ArgumentNullException>(() => SSL.GetError(null, 0));
        Assert.Throws<ArgumentNullException>(() => SSL.IsInInit(null));
        Assert.Throws<ArgumentNullException>(() => SSL.DoHandshake(null));
    }

    // Isolate handshake callbacks until tcnative's ByteBuffer BIO is available.
    private static void AttachMemoryBios(SSL.Connection ssl)
    {
        var setBio = LibSsl.Bind<SetBio>("SSL_set_bio");
        IntPtr input = SSL.NewMemBIO();
        IntPtr output = IntPtr.Zero;
        try
        {
            output = SSL.NewMemBIO();
            setBio(ssl, input, output);
        }
        catch
        {
            SSL.FreeBIO(input);
            SSL.FreeBIO(output);
            throw;
        }
    }
}
