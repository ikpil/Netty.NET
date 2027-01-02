using System;
using System.Runtime.InteropServices;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class LibSsl
{
    private static readonly IntPtr Handle = LibCrypto.IsLoaded() ? LibCrypto.LoadLibrary("libssl") : IntPtr.Zero;

    internal static bool IsLoaded()
    {
        return Handle != IntPtr.Zero;
    }

    private static T BindOptional<T>(string symbol) where T : Delegate
    {
        return NativeLibrary.TryGetExport(Handle, symbol, out var address)
            ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
    }

    internal static T Bind<T>(string symbol) where T : Delegate
    {
        if (!IsLoaded())
        {
            throw new DllNotFoundException("OpenSSL 3 libssl is unavailable.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Handle, symbol));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr BorrowedData(IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nuint CryptoBufferLength(IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int VerifyAlert(CLong result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr Method();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nuint ReadRandom(SSL.Connection ssl, [Out] byte[] output, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nuint ReadMasterKey(IntPtr session, [Out] byte[] output, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nuint PeerAlgorithms(SSL.Connection ssl, out IntPtr algorithms);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr AlgorithmName(ushort scheme, int includeCurve);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AddCertCompressionAlg(SSLContext ctx, ushort id, IntPtr compress, IntPtr decompress);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AddBytes(IntPtr output, byte[] data, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NewCryptoBuffer(byte[] data, nuint length, IntPtr pool);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AddContextCredential(SSLContext ctx, SSLCredential credential);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AddCredential(SSL.Connection ssl, SSLCredential credential);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetMaxCertList(SSLContext ctx, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetPrivateKeyMethod(SSLContext ctx, IntPtr method);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Initialize(ulong options, IntPtr settings);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetCiphers(SSLContext ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string ciphers);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr CipherName(IntPtr cipher);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NewContext(IntPtr method);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Release(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetSession(SSL.Connection ssl, IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong SessionTime(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong BoringSessionTime(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr ServerName(SSL.Connection ssl, int type);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr BorrowedPointer(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SessionOperation(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr SessionId(IntPtr session, out uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong Options(SSLContext ctx, ulong options);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint SetConnectionMode(SSL.Connection ssl, uint mode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint GetConnectionMode(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong ConnectionOptions(SSL.Connection ssl, ulong options);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong GetConnectionOptions(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetConnectionList(SSL.Connection ssl, [MarshalAs(UnmanagedType.LPUTF8Str)] string names);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong GetOptions(SSLContext ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong CallbackControl(SSLContext ctx, int command, IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong GetResponse(SSL.Connection ssl, int command, CLong value, out IntPtr response);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong Control(SSLContext ctx, int command, CLong value, IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetAlpnProtocols(SSLContext ctx, byte[] protocols, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetAlpnSelectCallback(SSLContext ctx, IntPtr callback, IntPtr arg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void GetAlpnSelection(SSL.Connection ssl, out IntPtr data, out uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetSessionIdContext(SSLContext ctx, byte[] value, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong Timeout(SSLContext ctx, CLong timeout);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong GetTimeout(SSLContext ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetServerName(SSLContext ctx, IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int AddClientCa(SSLContext ctx, IntPtr certificate);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Callback(SSLContext ctx, IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetData(SSLContext ctx, int index, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetData(IntPtr handle, int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NewSsl(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SetSslData(SSL.Connection ssl, int index, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetState(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SslOperation(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int GetError(SSL.Connection ssl, int result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetBio(SSL.Connection ssl, IntPtr input, IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr GetVersion(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Transfer(SSL.Connection ssl, ref byte buffer, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int UseCertificate(SSL.Connection ssl, IntPtr cert);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int UsePrivateKey(SSL.Connection ssl, SSL.PrivateKey key);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong SslControl(SSL.Connection ssl, int command, CLong value, IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ContextVerify(SSLContext ctx, int mode, IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ContextDepth(SSLContext ctx, int depth);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ConnectionVerify(SSL.Connection ssl, int mode, IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ConnectionDepth(SSL.Connection ssl, int depth);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SetVerifier(SSLContext ctx, IntPtr callback, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int GetStoreIndex();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr CurrentCipher(IntPtr ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int GetNid(IntPtr cipher);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate CLong CertificateTypes(IntPtr ssl, int command, CLong value, out IntPtr types);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr ClientCaList(IntPtr ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr CipherStack(SSL.Connection ssl);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SignatureAlgorithms(SSL.Connection ssl, int index, out int sign,
        IntPtr hash, out int signHash, IntPtr rawSign, IntPtr rawHash);

    internal static class Functions
    {
        internal static readonly PeerAlgorithms SSL_get0_peer_verify_algorithms =
            BindOptional<PeerAlgorithms>(nameof(SSL_get0_peer_verify_algorithms));
        internal static readonly AlgorithmName SSL_get_signature_algorithm_name =
            BindOptional<AlgorithmName>(nameof(SSL_get_signature_algorithm_name));
        internal static readonly AddCertCompressionAlg SSL_CTX_add_cert_compression_alg =
            BindOptional<AddCertCompressionAlg>(nameof(SSL_CTX_add_cert_compression_alg));
        internal static readonly AddBytes CBB_add_bytes = BindOptional<AddBytes>(nameof(CBB_add_bytes));
        internal static readonly NewCryptoBuffer CRYPTO_BUFFER_new =
            BindOptional<NewCryptoBuffer>(nameof(CRYPTO_BUFFER_new));
        internal static readonly SetMaxCertList SSL_CTX_set_max_cert_list =
            BindOptional<SetMaxCertList>(nameof(SSL_CTX_set_max_cert_list));
        internal static readonly SetPrivateKeyMethod SSL_CTX_set_private_key_method =
            BindOptional<SetPrivateKeyMethod>(nameof(SSL_CTX_set_private_key_method));
        internal static readonly Initialize OPENSSL_init_ssl = Bind<Initialize>(nameof(OPENSSL_init_ssl));
        internal static readonly SetCiphers SSL_CTX_set_cipher_list = Bind<SetCiphers>(nameof(SSL_CTX_set_cipher_list));
        internal static readonly SetCiphers SSL_CTX_set_ciphersuites = BindOptional<SetCiphers>(nameof(SSL_CTX_set_ciphersuites));
        internal static readonly CipherName SSL_CIPHER_get_name = Bind<CipherName>(nameof(SSL_CIPHER_get_name));
        internal static readonly CipherStack SSL_get_ciphers = Bind<CipherStack>(nameof(SSL_get_ciphers));
        internal static readonly SignatureAlgorithms SSL_get_sigalgs = BindOptional<SignatureAlgorithms>(nameof(SSL_get_sigalgs));
        internal static readonly CertificateTypes GetCertificateTypes = Bind<CertificateTypes>("SSL_ctrl");
        internal static readonly ClientCaList SSL_get_client_CA_list = Bind<ClientCaList>(nameof(SSL_get_client_CA_list));
        internal static readonly AddClientCa SSL_CTX_add_client_CA = Bind<AddClientCa>(nameof(SSL_CTX_add_client_CA));
        internal static readonly Callback SSL_CTX_set_client_cert_cb = Bind<Callback>(nameof(SSL_CTX_set_client_cert_cb));
        internal static readonly SetVerifier SSL_CTX_set_cert_cb = Bind<SetVerifier>(nameof(SSL_CTX_set_cert_cb));
        internal static readonly SetVerifier SSL_CTX_set_cert_verify_callback = Bind<SetVerifier>(nameof(SSL_CTX_set_cert_verify_callback));
        internal static readonly GetStoreIndex SSL_get_ex_data_X509_STORE_CTX_idx = Bind<GetStoreIndex>(nameof(SSL_get_ex_data_X509_STORE_CTX_idx));
        internal static readonly CurrentCipher SSL_get_current_cipher = Bind<CurrentCipher>(nameof(SSL_get_current_cipher));
        internal static readonly GetNid SSL_CIPHER_get_kx_nid = Bind<GetNid>(nameof(SSL_CIPHER_get_kx_nid));
        internal static readonly GetNid SSL_CIPHER_get_auth_nid = Bind<GetNid>(nameof(SSL_CIPHER_get_auth_nid));
        internal static readonly UseCertificate SSL_use_certificate = Bind<UseCertificate>(nameof(SSL_use_certificate));
        internal static readonly UsePrivateKey SSL_use_PrivateKey = Bind<UsePrivateKey>(nameof(SSL_use_PrivateKey));
        internal static readonly SslOperation SSL_check_private_key = Bind<SslOperation>(nameof(SSL_check_private_key));
        internal static readonly SslControl SSL_ctrl = Bind<SslControl>(nameof(SSL_ctrl));
        internal static readonly Transfer SSL_write = Bind<Transfer>(nameof(SSL_write));
        internal static readonly Transfer SSL_read = Bind<Transfer>(nameof(SSL_read));
        internal static readonly SslOperation SSL_pending = Bind<SslOperation>(nameof(SSL_pending));
        internal static readonly GetVersion SSL_get_version = Bind<GetVersion>(nameof(SSL_get_version));
        internal static readonly SslOperation SSL_version = Bind<SslOperation>(nameof(SSL_version));
        internal static readonly ContextVerify SSL_CTX_set_custom_verify =
            BindOptional<ContextVerify>(nameof(SSL_CTX_set_custom_verify));
        internal static readonly BorrowedData SSL_get0_peer_certificates =
            BindOptional<BorrowedData>(nameof(SSL_get0_peer_certificates));
        internal static readonly BorrowedData CRYPTO_BUFFER_data = BindOptional<BorrowedData>(nameof(CRYPTO_BUFFER_data));
        internal static readonly CryptoBufferLength CRYPTO_BUFFER_len =
            BindOptional<CryptoBufferLength>(nameof(CRYPTO_BUFFER_len));
        internal static readonly VerifyAlert SSL_alert_from_verify_result =
            BindOptional<VerifyAlert>(nameof(SSL_alert_from_verify_result));
        internal static readonly ContextVerify SSL_CTX_set_verify = Bind<ContextVerify>(nameof(SSL_CTX_set_verify));
        internal static readonly ContextDepth SSL_CTX_set_verify_depth = Bind<ContextDepth>(nameof(SSL_CTX_set_verify_depth));
        internal static readonly ConnectionVerify SSL_set_verify = Bind<ConnectionVerify>(nameof(SSL_set_verify));
        internal static readonly ConnectionDepth SSL_set_verify_depth = Bind<ConnectionDepth>(nameof(SSL_set_verify_depth));
        internal static readonly SetBio SSL_set_bio = Bind<SetBio>(nameof(SSL_set_bio));
        internal static readonly NewSsl SSL_new = Bind<NewSsl>(nameof(SSL_new));
        internal static readonly Callback SSL_CTX_sess_set_new_cb = Bind<Callback>(nameof(SSL_CTX_sess_set_new_cb));
        internal static readonly Callback SSL_CTX_sess_set_get_cb = Bind<Callback>(nameof(SSL_CTX_sess_set_get_cb));
        internal static readonly SessionId SSL_SESSION_get_id = Bind<SessionId>(nameof(SSL_SESSION_get_id));
        internal static readonly SessionOperation SSL_SESSION_should_be_single_use = LibCrypto.BoringSsl
            ? Bind<SessionOperation>(nameof(SSL_SESSION_should_be_single_use)) : null;
        internal static readonly SessionOperation SSL_SESSION_up_ref = Bind<SessionOperation>(nameof(SSL_SESSION_up_ref));
        internal static readonly Release SSL_SESSION_free = Bind<Release>(nameof(SSL_SESSION_free));
        internal static readonly SetSession SSL_set_session = Bind<SetSession>(nameof(SSL_set_session));
        internal static readonly SslOperation SSL_session_reused = Bind<SslOperation>(nameof(SSL_session_reused));
        internal static readonly SslOperation SSL_shutdown = Bind<SslOperation>(nameof(SSL_shutdown));
        internal static readonly BorrowedPointer SSL_get0_peer_certificate = Bind<BorrowedPointer>(LibCrypto.BoringSsl ? "SSL_get_peer_certificate" : nameof(SSL_get0_peer_certificate));
        internal static readonly BorrowedPointer SSL_get_peer_cert_chain = Bind<BorrowedPointer>(nameof(SSL_get_peer_cert_chain));
        // SSL_get0_group_name was added in OpenSSL 3.2.
        internal static readonly BorrowedPointer SSL_get0_group_name = BindOptional<BorrowedPointer>(nameof(SSL_get0_group_name));
        internal static readonly ServerName SSL_get_servername = Bind<ServerName>(nameof(SSL_get_servername));
        internal static readonly ReadRandom SSL_get_client_random = Bind<ReadRandom>(nameof(SSL_get_client_random));
        internal static readonly ReadRandom SSL_get_server_random = Bind<ReadRandom>(nameof(SSL_get_server_random));
        internal static readonly ReadMasterKey SSL_SESSION_get_master_key = Bind<ReadMasterKey>(nameof(SSL_SESSION_get_master_key));
        internal static readonly BorrowedPointer SSL_get_session = Bind<BorrowedPointer>(nameof(SSL_get_session));
        // BoringSSL returns uint64_t even on Windows, where OpenSSL returns a 32-bit long.
        private static readonly SessionTime OpenSslSessionTime = LibCrypto.BoringSsl
            ? null : Bind<SessionTime>(nameof(SSL_SESSION_get_time));
        private static readonly BoringSessionTime BoringSslSessionTime = LibCrypto.BoringSsl
            ? Bind<BoringSessionTime>(nameof(SSL_SESSION_get_time)) : null;

        internal static long SSL_SESSION_get_time(IntPtr session)
        {
            return LibCrypto.BoringSsl ? (long)BoringSslSessionTime(session) : OpenSslSessionTime(session).Value;
        }

        internal static readonly SslOperation SSL_get_shutdown = Bind<SslOperation>(nameof(SSL_get_shutdown));
        internal static readonly Release SSL_free = Bind<Release>(nameof(SSL_free));
        internal static readonly SetSslData SSL_set_ex_data = Bind<SetSslData>(nameof(SSL_set_ex_data));
        internal static readonly SetState SSL_set_accept_state = Bind<SetState>(nameof(SSL_set_accept_state));
        internal static readonly SetState SSL_set_connect_state = Bind<SetState>(nameof(SSL_set_connect_state));
        internal static readonly SslOperation SSL_in_init = Bind<SslOperation>(nameof(SSL_in_init));
        internal static readonly SslOperation SSL_do_handshake = Bind<SslOperation>(nameof(SSL_do_handshake));
        internal static readonly GetError SSL_get_error = Bind<GetError>(nameof(SSL_get_error));
        internal static readonly Method TLS_client_method = Bind<Method>(nameof(TLS_client_method));
        internal static readonly Method TLS_server_method = Bind<Method>(nameof(TLS_server_method));
        internal static readonly Method TLS_method = Bind<Method>(nameof(TLS_method));
        internal static readonly NewContext SSL_CTX_new = Bind<NewContext>(LibCrypto.BoringSsl ? "netty_SSL_CTX_new" : nameof(SSL_CTX_new));
        internal static readonly Release SSL_CTX_free = Bind<Release>(nameof(SSL_CTX_free));
        internal static readonly SetConnectionMode SSL_set_mode = LibCrypto.BoringSsl
            ? Bind<SetConnectionMode>(nameof(SSL_set_mode)) : null;
        internal static readonly GetConnectionMode SSL_get_mode = LibCrypto.BoringSsl
            ? Bind<GetConnectionMode>(nameof(SSL_get_mode)) : null;
        internal static readonly GetConnectionOptions SSL_get_options = Bind<GetConnectionOptions>(nameof(SSL_get_options));
        internal static readonly AddContextCredential SSL_CTX_add1_credential =
            BindOptional<AddContextCredential>(nameof(SSL_CTX_add1_credential));
        internal static readonly AddCredential SSL_add1_credential =
            BindOptional<AddCredential>(nameof(SSL_add1_credential));
        internal static readonly SetConnectionList SSL_set1_groups_list =
            BindOptional<SetConnectionList>(nameof(SSL_set1_groups_list));
        internal static readonly SetConnectionList SSL_set_cipher_list = Bind<SetConnectionList>(nameof(SSL_set_cipher_list));
        internal static readonly SetConnectionList SSL_set_ciphersuites = BindOptional<SetConnectionList>(nameof(SSL_set_ciphersuites));
        internal static readonly ConnectionOptions SSL_clear_options = Bind<ConnectionOptions>(nameof(SSL_clear_options));
        internal static readonly ConnectionOptions SSL_set_options = Bind<ConnectionOptions>(nameof(SSL_set_options));
        internal static readonly Options SSL_CTX_set_options = Bind<Options>(nameof(SSL_CTX_set_options));
        internal static readonly Options SSL_CTX_clear_options = Bind<Options>(nameof(SSL_CTX_clear_options));
        internal static readonly GetOptions SSL_CTX_get_options = Bind<GetOptions>(nameof(SSL_CTX_get_options));
        internal static readonly SetServerName SSL_CTX_set_tlsext_servername_callback =
            BindOptional<SetServerName>(nameof(SSL_CTX_set_tlsext_servername_callback));
        internal static readonly SetServerName SSL_CTX_set_tlsext_servername_arg =
            BindOptional<SetServerName>(nameof(SSL_CTX_set_tlsext_servername_arg));
        internal static readonly CallbackControl SSL_CTX_callback_ctrl = Bind<CallbackControl>(nameof(SSL_CTX_callback_ctrl));
        internal static readonly GetResponse GetOcspResponse = Bind<GetResponse>("SSL_ctrl");
        internal static readonly Control SSL_CTX_ctrl = Bind<Control>(nameof(SSL_CTX_ctrl));
        internal static readonly SetAlpnSelectCallback SSL_CTX_set_next_proto_select_cb =
            BindOptional<SetAlpnSelectCallback>(nameof(SSL_CTX_set_next_proto_select_cb));
        internal static readonly SetAlpnSelectCallback SSL_CTX_set_next_protos_advertised_cb =
            BindOptional<SetAlpnSelectCallback>(nameof(SSL_CTX_set_next_protos_advertised_cb));
        internal static readonly GetAlpnSelection SSL_get0_next_proto_negotiated =
            BindOptional<GetAlpnSelection>(nameof(SSL_get0_next_proto_negotiated));
        internal static readonly SetAlpnProtocols SSL_CTX_set_alpn_protos =
            BindOptional<SetAlpnProtocols>(nameof(SSL_CTX_set_alpn_protos));
        internal static readonly SetAlpnSelectCallback SSL_CTX_set_alpn_select_cb =
            BindOptional<SetAlpnSelectCallback>(nameof(SSL_CTX_set_alpn_select_cb));
        internal static readonly GetAlpnSelection SSL_get0_alpn_selected =
            BindOptional<GetAlpnSelection>(nameof(SSL_get0_alpn_selected));
        internal static readonly SetSessionIdContext SSL_CTX_set_session_id_context =
            Bind<SetSessionIdContext>(nameof(SSL_CTX_set_session_id_context));
        internal static readonly Timeout SSL_CTX_set_timeout = Bind<Timeout>(nameof(SSL_CTX_set_timeout));
        internal static readonly GetTimeout SSL_CTX_get_timeout = Bind<GetTimeout>(nameof(SSL_CTX_get_timeout));
        internal static readonly Callback SSL_CTX_set_default_passwd_cb = Bind<Callback>(nameof(SSL_CTX_set_default_passwd_cb));
        internal static readonly Callback SSL_CTX_set_default_passwd_cb_userdata = Bind<Callback>(nameof(SSL_CTX_set_default_passwd_cb_userdata));
        internal static readonly Callback SSL_CTX_set_info_callback = Bind<Callback>(nameof(SSL_CTX_set_info_callback));
        internal static readonly SetData SSL_CTX_set_ex_data = Bind<SetData>(nameof(SSL_CTX_set_ex_data));
        internal static readonly GetData SSL_get_ex_data = Bind<GetData>(nameof(SSL_get_ex_data));
        internal static readonly GetData SSL_CTX_get_ex_data = Bind<GetData>(nameof(SSL_CTX_get_ex_data));
    }
}
