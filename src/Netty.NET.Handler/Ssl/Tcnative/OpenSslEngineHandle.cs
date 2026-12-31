using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Netty.NET.Handler.Ssl.Tcnative;

// ENGINE exports are optional in OpenSSL 3. Resolve them only for an explicit engine.
internal sealed class OpenSslEngineHandle : SafeHandle
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ById([MarshalAs(UnmanagedType.LPUTF8Str)] string id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Command(IntPtr engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string command,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int optional);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetDefault(IntPtr engine, uint methods);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RegisterAll();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WrapCallback(IntPtr callback, int verify);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr LoadKey(OpenSslEngineHandle engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string id,
        IntPtr ui, [In] byte[] password);

    private readonly LibCrypto.UpRef _free = LibCrypto.Bind<LibCrypto.UpRef>("ENGINE_free");
    private readonly LibCrypto.UpRef _finish = LibCrypto.Bind<LibCrypto.UpRef>("ENGINE_finish");
    private readonly LoadKey _load = LibCrypto.Bind<LoadKey>("ENGINE_load_private_key");
    private readonly LibCrypto.Release _destroyUi = LibCrypto.Bind<LibCrypto.Release>("UI_destroy_method");
    private bool _initialized;
    private IntPtr _ui;

    private OpenSslEngineHandle() : base(IntPtr.Zero, true)
    {
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal static OpenSslEngineHandle Initialize(string name)
    {
        LibCrypto.Bind<LibCrypto.ClearError>("ENGINE_load_builtin_engines")();
        if (name == "auto")
        {
            LibCrypto.Bind<RegisterAll>("ENGINE_register_all_complete")();
            return null;
        }

        var engine = new OpenSslEngineHandle();
        try
        {
            engine.Open(name);
            return engine;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    private void Open(string name)
    {
        var byId = LibCrypto.Bind<ById>("ENGINE_by_id");
        SetHandle(byId(name));
        if (IsInvalid)
        {
            SSL.ClearError();
            SetHandle(byId("dynamic"));
            var command = LibCrypto.Bind<Command>("ENGINE_ctrl_cmd_string");
            if (IsInvalid || command(handle, "SO_PATH", name, 0) != 1 || command(handle, "LOAD", null, 0) != 1)
            {
                throw Error("Unable to load OpenSSL engine");
            }
        }

        const uint EngineMethodAll = 0xffff;
        _initialized = LibCrypto.Bind<LibCrypto.UpRef>("ENGINE_init")(handle) == 1;
        if (!_initialized || LibCrypto.Bind<SetDefault>("ENGINE_set_default")(handle, EngineMethodAll) != 1)
        {
            throw Error("Unable to initialize OpenSSL engine");
        }

        // Use the non-interactive PEM password callback for OpenSSL UI prompts.
        _ui = LibCrypto.Bind<WrapCallback>("UI_UTIL_wrap_read_pem_callback")(SSLContext.PasswordCallbackAddress, 0);
        if (_ui == IntPtr.Zero)
        {
            throw Error("Unable to initialize OpenSSL engine UI");
        }
    }

    internal SSL.PrivateKey LoadPrivateKey(string id, string password)
    {
        byte[] bytes = password == null ? null : Encoding.UTF8.GetBytes(password + '\0');
        try
        {
            IntPtr key = _load(this, id, _ui, bytes);
            if (key == IntPtr.Zero)
            {
                throw Error("Unable to load private key");
            }

            return new SSL.PrivateKey(key);
        }
        finally
        {
            if (bytes != null)
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
    }

    private static InvalidOperationException Error(string message)
    {
        string error = SSL.GetLastError();
        SSL.ClearError();
        return new InvalidOperationException(message + " (" + error + ")");
    }

    protected override bool ReleaseHandle()
    {
        if (_ui != IntPtr.Zero)
        {
            _destroyUi(_ui);
        }

        if (_initialized)
        {
            _finish(handle);
        }

        return _free(handle) == 1;
    }
}
