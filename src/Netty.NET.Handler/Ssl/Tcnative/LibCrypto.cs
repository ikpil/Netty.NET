using System;
using System.Runtime.InteropServices;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class LibCrypto
{
    // Keep the library loaded for the lifetime of its function pointers.
    internal static readonly bool BoringSsl = string.Equals(
        SystemPropertyUtil.Get("io.netty.handler.ssl.openssl.backend"), "boringssl", StringComparison.OrdinalIgnoreCase);
    internal static readonly string BoringSslLibrary = OperatingSystem.IsWindows() ? "netty_boringssl.dll"
        : OperatingSystem.IsMacOS() ? "libnetty_boringssl.dylib"
        : OperatingSystem.IsLinux() ? "libnetty_boringssl.so" : null;
    private static readonly IntPtr Handle = Load();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CULong GetNumber();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetVersion(int type);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ErrorString(CULong number, [Out] byte[] buffer, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ClearError();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetMethod();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr BioNew(IntPtr method);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BioWrite(IntPtr bio, ref byte buffer, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BioFree(IntPtr bio);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NewIndex(int type, CLong arg, IntPtr data, IntPtr create, IntPtr duplicate, IntPtr free);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Digest(byte[] data, nuint length, [Out] byte[] result, IntPtr size, IntPtr type, IntPtr engine);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr ReadPem(IntPtr bio, IntPtr value, IntPtr callback, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int StackPush(SSL.X509Chain chain, IntPtr cert);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int StackSize(SSL.X509Chain chain);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr StackValue(SSL.X509Chain chain, int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void StackPopFree(IntPtr chain, IntPtr free);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Release(IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr ReadPrivateKey(IntPtr bio, IntPtr value, IntPtr callback, [In] byte[] password);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong BioControl(IntPtr bio, int command, CLong number, IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int UpRef(IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetExData(IntPtr store, int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetUntrusted(IntPtr store);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetStoreError(IntPtr store, int error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BorrowedStackSize(IntPtr stack);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr BorrowedStackValue(IntPtr stack, int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int EncodeCertificate(IntPtr certificate, ref IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr CryptoMalloc(nuint size, IntPtr file, int line);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void CryptoFree(IntPtr pointer, IntPtr file, int line);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NidName(int nid);

    internal static class Functions
    {
        internal static readonly BorrowedStackSize UntrustedCount = Bind<BorrowedStackSize>("OPENSSL_sk_num");
        internal static readonly BorrowedStackValue UntrustedValue = Bind<BorrowedStackValue>("OPENSSL_sk_value");
        internal static readonly GetExData X509_STORE_CTX_get_ex_data = Bind<GetExData>(nameof(X509_STORE_CTX_get_ex_data));
        internal static readonly GetUntrusted X509_STORE_CTX_get0_untrusted = Bind<GetUntrusted>(nameof(X509_STORE_CTX_get0_untrusted));
        internal static readonly SetStoreError X509_STORE_CTX_set_error = Bind<SetStoreError>(nameof(X509_STORE_CTX_set_error));
        internal static readonly EncodeCertificate i2d_X509_NAME = Bind<EncodeCertificate>(nameof(i2d_X509_NAME));
        internal static readonly EncodeCertificate i2d_X509 = Bind<EncodeCertificate>(nameof(i2d_X509));
        internal static readonly CryptoMalloc CRYPTO_malloc = Bind<CryptoMalloc>(nameof(CRYPTO_malloc));
        internal static readonly CryptoFree CRYPTO_free = Bind<CryptoFree>(nameof(CRYPTO_free));
        internal static readonly NidName OBJ_nid2ln = Bind<NidName>(nameof(OBJ_nid2ln));
        internal static readonly UpRef X509_up_ref = Bind<UpRef>(nameof(X509_up_ref));
        internal static readonly UpRef EVP_PKEY_up_ref = Bind<UpRef>(nameof(EVP_PKEY_up_ref));
        internal static readonly ReadPrivateKey PEM_read_bio_PrivateKey = Bind<ReadPrivateKey>(nameof(PEM_read_bio_PrivateKey));
        internal static readonly Release EVP_PKEY_free = Bind<Release>(nameof(EVP_PKEY_free));
        internal static readonly BioControl BIO_ctrl = Bind<BioControl>(nameof(BIO_ctrl));
        internal static readonly GetNumber ERR_peek_error = Bind<GetNumber>(nameof(ERR_peek_error));
        internal static readonly ReadPem PEM_read_bio_X509 = Bind<ReadPem>(nameof(PEM_read_bio_X509));
        internal static readonly GetMethod OPENSSL_sk_new_null = Bind<GetMethod>(nameof(OPENSSL_sk_new_null));
        internal static readonly StackPush OPENSSL_sk_push = Bind<StackPush>(nameof(OPENSSL_sk_push));
        internal static readonly StackSize OPENSSL_sk_num = Bind<StackSize>(nameof(OPENSSL_sk_num));
        internal static readonly StackValue OPENSSL_sk_value = Bind<StackValue>(nameof(OPENSSL_sk_value));
        internal static readonly StackPopFree OPENSSL_sk_pop_free = Bind<StackPopFree>(nameof(OPENSSL_sk_pop_free));
        internal static readonly IntPtr X509FreeAddress = NativeLibrary.GetExport(Handle, "X509_free");
        internal static readonly Release X509_free = Bind<Release>(nameof(X509_free));
        internal static readonly Digest EVP_Digest = Bind<Digest>(nameof(EVP_Digest));
        internal static readonly GetMethod EVP_sha1 = Bind<GetMethod>(nameof(EVP_sha1));
        internal static readonly NewIndex CRYPTO_get_ex_new_index = Bind<NewIndex>(nameof(CRYPTO_get_ex_new_index));
        internal static readonly GetMethod BIO_s_mem = Bind<GetMethod>(nameof(BIO_s_mem));
        internal static readonly BioNew BIO_new = Bind<BioNew>(nameof(BIO_new));
        internal static readonly BioWrite BIO_write = Bind<BioWrite>(nameof(BIO_write));
        internal static readonly BioFree BIO_free = Bind<BioFree>(nameof(BIO_free));
        internal static readonly GetNumber OpenSSL_version_num = Bind<GetNumber>(nameof(OpenSSL_version_num));
        internal static readonly GetVersion OpenSSL_version = Bind<GetVersion>(nameof(OpenSSL_version));
        internal static readonly GetNumber ERR_get_error = Bind<GetNumber>(nameof(ERR_get_error));
        internal static readonly ErrorString ERR_error_string_n = Bind<ErrorString>(nameof(ERR_error_string_n));
        internal static readonly ClearError ERR_clear_error = Bind<ClearError>(nameof(ERR_clear_error));
    }

    internal static bool IsLoaded()
    {
        return Handle != IntPtr.Zero;
    }

    private static IntPtr Load()
    {
        if (BoringSsl)
        {
            if (BoringSslLibrary != null && NativeLibrary.TryLoad(BoringSslLibrary, typeof(LibCrypto).Assembly,
                    DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories, out var module))
            {
                if (NativeLibrary.TryGetExport(module, "netty_boringssl_abi", out var symbol) &&
                    Marshal.GetDelegateForFunctionPointer<AbiVersion>(symbol)() == 1)
                {
                    return module;
                }

                NativeLibrary.Free(module);
            }

            return IntPtr.Zero;
        }

        return LoadLibrary("libcrypto");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AbiVersion();

    internal static IntPtr LoadLibrary(string library)
    {
        if (BoringSsl)
        {
            return Handle;
        }

        string name;
        if (OperatingSystem.IsWindows())
        {
            name = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => library + "-3-x64.dll",
                Architecture.Arm64 => library + "-3-arm64.dll",
                _ => library + "-3.dll"
            };
        }
        else if (OperatingSystem.IsMacOS())
        {
            name = library + ".3.dylib";
        }
        else
        {
            name = library + ".so.3";
        }

        const DllImportSearchPath search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories;
        NativeLibrary.TryLoad(name, typeof(LibCrypto).Assembly, search, out IntPtr handle);
        return handle;
    }

    internal static T Bind<T>(string symbol) where T : Delegate
    {
        if (Handle == IntPtr.Zero)
        {
            throw new DllNotFoundException("OpenSSL 3 libcrypto is unavailable.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Handle, symbol));
    }
}
