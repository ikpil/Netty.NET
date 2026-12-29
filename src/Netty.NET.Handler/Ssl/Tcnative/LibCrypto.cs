using System;
using System.Runtime.InteropServices;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class LibCrypto
{
    // Keep the library loaded for the lifetime of its function pointers.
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
    internal delegate IntPtr BioMethod();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr BioNew(IntPtr method);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BioWrite(IntPtr bio, ref byte buffer, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BioFree(IntPtr bio);

    internal static class Functions
    {
        internal static readonly BioMethod BIO_s_mem = Bind<BioMethod>(nameof(BIO_s_mem));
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
        string name;
        if (OperatingSystem.IsWindows())
        {
            name = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "libcrypto-3-x64.dll",
                Architecture.Arm64 => "libcrypto-3-arm64.dll",
                _ => "libcrypto-3.dll"
            };
        }
        else if (OperatingSystem.IsMacOS())
        {
            name = "libcrypto.3.dylib";
        }
        else
        {
            name = "libcrypto.so.3";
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
