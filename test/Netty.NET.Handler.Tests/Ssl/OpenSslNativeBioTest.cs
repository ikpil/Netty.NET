using System;
using System.Runtime.InteropServices;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslNativeBioTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetBio(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TestFlags(IntPtr bio, int flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Read(IntPtr bio, [Out] byte[] buffer, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Puts(IntPtr bio, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate CLong Control(IntPtr bio, int command, CLong value, IntPtr pointer);

    [Fact]
    public void NativeReadAndWriteResetRetryFlags()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        ByteBufferBio bio = SSL.BioNewByteBuffer(ssl, 3);
        IntPtr native = LibSsl.Bind<GetBio>("SSL_get_rbio")(ssl);
        Assert.Equal(native, LibSsl.Bind<GetBio>("SSL_get_wbio")(ssl));
        var flags = LibCrypto.Bind<TestFlags>("BIO_test_flags");
        var read = LibCrypto.Bind<Read>("BIO_read");
        byte[] output = new byte[4];

        Assert.Equal(-1, read(native, output, output.Length));
        Assert.Equal(0x09, flags(native, 0x0f));
        SSL.BioSetByteBuffer(bio, new byte[] { 1, 2, 3 }, 2, false);
        Assert.Equal(2, read(native, output, output.Length));
        Assert.Equal(0, flags(native, 0x0f));
        Assert.Equal(new byte[] { 1, 2, 0, 0 }, output);

        Assert.Equal(3, SSL.BioWrite(native, [3, 4, 5, 6], 4));
        Assert.Equal(-1, SSL.BioWrite(native, [6], 1));
        Assert.Equal(0x0a, flags(native, 0x0f));
        SSL.BioSetByteBuffer(bio, output, output.Length, true);
        Assert.Equal(1, SSL.BioWrite(native, [6], 1));
        Assert.Equal(0, flags(native, 0x0f));
        Assert.Equal(new byte[] { 3, 4, 5, 6 }, output);
    }

    [Fact]
    public void NativeStringAndControlCallbacks()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSL.Connection ssl = SSL.NewSSL(ctx, true);
        ByteBufferBio bio = SSL.BioNewByteBuffer(ssl, 4);
        IntPtr native = LibSsl.Bind<GetBio>("SSL_get_wbio")(ssl);
        var ctrl = LibCrypto.Bind<Control>("BIO_ctrl");
        var puts = LibCrypto.Bind<Puts>("BIO_puts");
        var gets = LibCrypto.Bind<Read>("BIO_gets");
        byte[] output = new byte[4];

        Assert.Equal(1, ctrl(native, 8, default, IntPtr.Zero).Value);
        Assert.Equal(1, ctrl(native, 9, default, IntPtr.Zero).Value);
        Assert.Equal(0, ctrl(native, 8, default, IntPtr.Zero).Value);
        Assert.Equal(1, ctrl(native, 11, default, IntPtr.Zero).Value);
        Assert.Equal(1, ctrl(native, 104, default, IntPtr.Zero).Value);
        Assert.Equal(0, ctrl(native, 999, default, IntPtr.Zero).Value);
        Assert.Equal(-2, gets(native, output, output.Length));
        Assert.Equal(3, puts(native, "abc"));
        SSL.BioSetByteBuffer(bio, output, output.Length, true);
        Assert.Equal(3, SSL.BioFlushByteBuffer(bio));
        Assert.Equal(new byte[] { 97, 98, 99, 0 }, output);
    }

    [Fact]
    public void SslOwnsTheSharedBioUntilReplacementOrFree()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        Assert.Throws<ArgumentNullException>(() => SSL.BioNewByteBuffer(null, 0));
        Assert.Throws<ArgumentException>(() => SSL.BioNewByteBuffer(ssl, 0));
        Assert.Throws<ArgumentException>(() => SSL.BioNewByteBuffer(ssl, -1));
        Assert.Throws<ArgumentNullException>(() => SSL.BioSetFd(null, 0));
        SSL.BioSetFd(ssl, -1);

        ByteBufferBio first = SSL.BioNewByteBuffer(ssl, 8);
        SSL.BioSetByteBuffer(first, new byte[1], 1, true);
        ByteBufferBio second = SSL.BioNewByteBuffer(ssl, 8);
        Assert.Equal(0, SSL.BioLengthByteBuffer(first));
        Assert.Throws<ObjectDisposedException>(() => SSL.BioSetByteBuffer(first, new byte[1], 1, true));

        SSL.BioSetByteBuffer(second, new byte[1], 1, true);
        SSL.FreeSSL(ssl);
        Assert.Equal(0, SSL.BioLengthByteBuffer(second));
        Assert.Throws<ObjectDisposedException>(() => SSL.BioSetByteBuffer(second, new byte[1], 1, true));
        Assert.Throws<ObjectDisposedException>(() => SSL.BioNewByteBuffer(ssl, 8));
    }
}
