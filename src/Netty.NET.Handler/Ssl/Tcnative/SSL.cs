/*
 * Copyright 2016 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */
/*
 *  Licensed to the Apache Software Foundation (ASF) under one or more
 *  contributor license agreements.  See the NOTICE file distributed with
 *  this work for additional information regarding copyright ownership.
 *  The ASF licenses this file to You under the Apache License, Version 2.0
 *  (the "License"); you may not use this file except in compliance with
 *  the License.  You may obtain a copy of the License at
 *
 *      http://www.apache.org/licenses/LICENSE-2.0
 *
 *  Unless required by applicable law or agreed to in writing, software
 *  distributed under the License is distributed on an "AS IS" BASIS,
 *  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 *  See the License for the specific language governing permissions and
 *  limitations under the License.
 */

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using static Netty.NET.Handler.Ssl.Tcnative.LibSsl.Functions;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class SSL
{
    // BoringSSL excludes compression from SSL3_RT_MAX_ENCRYPTED_LENGTH.
    internal static readonly int SSL_MAX_ENCRYPTED_LENGTH =
        SslHandler.MAX_PLAINTEXT_LENGTH + (LibCrypto.BoringSsl ? 0 : 1024) + 256 + 64;

    internal const int SSL_PROTOCOL_NONE = 0;
    internal const int SSL_PROTOCOL_SSLV2 = 1 << 0;
    internal const int SSL_PROTOCOL_SSLV3 = 1 << 1;
    internal const int SSL_PROTOCOL_TLSV1 = 1 << 2;
    internal const int SSL_PROTOCOL_TLSV1_1 = 1 << 3;
    internal const int SSL_PROTOCOL_TLSV1_2 = 1 << 4;
    internal const int SSL_PROTOCOL_TLSV1_3 = 1 << 5;
    internal const int SSL_PROTOCOL_TLS = SSL_PROTOCOL_SSLV3 | SSL_PROTOCOL_TLSV1 | SSL_PROTOCOL_TLSV1_1
        | SSL_PROTOCOL_TLSV1_2 | SSL_PROTOCOL_TLSV1_3;
    internal const int SSL_PROTOCOL_ALL = SSL_PROTOCOL_SSLV2 | SSL_PROTOCOL_TLS;

    internal const int SSL_CVERIFY_IGNORED = -1;
    internal const int SSL_CVERIFY_NONE = 0;
    internal const int SSL_CVERIFY_OPTIONAL = 1;
    internal const int SSL_CVERIFY_REQUIRED = 2;
    internal const int SSL_SELECTOR_FAILURE_NO_ADVERTISE = 0;
    internal const int SSL_SELECTOR_FAILURE_CHOOSE_MY_LAST_PROTOCOL = 1;

    internal const int SSL_CERT_COMPRESSION_DIRECTION_COMPRESS = 1;
    internal const int SSL_CERT_COMPRESSION_DIRECTION_DECOMPRESS = 2;
    internal const int SSL_CERT_COMPRESSION_DIRECTION_BOTH = 3;

    internal const int SSL_MODE_CLIENT = 0;
    internal const int SSL_MODE_SERVER = 1;
    internal const int SSL_MODE_COMBINED = 2;

    internal static readonly int SSL_OP_LEGACY_SERVER_CONNECT = LibCrypto.BoringSsl ? 0 : 1 << 2;
    internal static readonly int SSL_OP_NO_SESSION_RESUMPTION_ON_RENEGOTIATION = LibCrypto.BoringSsl ? 0 : 1 << 16;
    internal static readonly int SSL_OP_NO_COMPRESSION = LibCrypto.BoringSsl ? 0 : 1 << 17;
    internal static readonly int SSL_OP_ALLOW_UNSAFE_LEGACY_RENEGOTIATION = LibCrypto.BoringSsl ? 0 : 1 << 18;
    internal const int SSL_OP_NO_TICKET = 1 << 14;
    internal const int SSL_OP_CIPHER_SERVER_PREFERENCE = 1 << 22;
    private const int SSL_CTRL_MODE = 33;
    internal const int SSL_MODE_ENABLE_PARTIAL_WRITE = 1;
    internal const int SSL_MODE_ACCEPT_MOVING_WRITE_BUFFER = 2;
    internal static readonly int SSL_OP_NO_SSLV3 = LibCrypto.BoringSsl ? 0 : 1 << 25;
    internal const int SSL_OP_NO_TLSV1 = 1 << 26;
    internal const int SSL_OP_NO_TLSV1_2 = 1 << 27;
    internal const int SSL_OP_NO_TLSV1_1 = 1 << 28;
    internal const int SSL_OP_NO_TLSV1_3 = 1 << 29;
    internal static readonly int SSL_MODE_AUTO_RETRY = LibCrypto.BoringSsl ? 0 : 4;
    internal static readonly int SSL_MODE_RELEASE_BUFFERS = LibCrypto.BoringSsl ? 0 : 16;
    internal const int SSL_SESS_CACHE_OFF = 0;
    internal const int SSL_SESS_CACHE_CLIENT = 1;
    internal const int SSL_SESS_CACHE_SERVER = 2;
    internal const int SSL_SESS_CACHE_NO_INTERNAL_LOOKUP = 0x100;
    internal const int SSL_SESS_CACHE_NO_INTERNAL_STORE = 0x200;

    internal const int SSL_SENT_SHUTDOWN = 1;
    internal const int SSL_RECEIVED_SHUTDOWN = 2;
    internal const int SSL_ERROR_SSL = 1;
    internal const int SSL_ERROR_SYSCALL = 5;
    internal const int SSL_ERROR_ZERO_RETURN = 6;
    internal const int SSL_ERROR_WANT_READ = 2;
    internal const int SSL_ERROR_WANT_WRITE = 3;
    internal const int SSL_ERROR_WANT_X509_LOOKUP = 4;
    internal const int SSL_ERROR_WANT_CERTIFICATE_VERIFY = 16;
    internal const int SSL_ERROR_WANT_PRIVATE_KEY_OPERATION = 13;

    private const int SSL_CTRL_CHAIN_CERT = 89;
    private const int ERR_LEN = 256;
    private const int OPENSSL_VERSION = 0;

    internal sealed class SslState
    {
        internal readonly SSLContext.ContextState Context;
        internal int VerifyDepth;
        internal int VerifyMode;
        internal SSLTask Task;
        internal bool TaskConsumed;
        internal int HandshakeCount;
        internal Exception CallbackFailure;

        internal int CheckCallback(Connection ssl, int result)
        {
            if (CallbackFailure != null)
            {
                Exception failure = CallbackFailure;
                CallbackFailure = null;
                if (result <= 0 && ssl.ExtendedSession != null)
                {
                    // Both SSL_read and SSL_do_handshake can run certificate callbacks.
                    // Let the engine drain the alert before surfacing the failure.
                    ssl.InitHandshakeException(failure);
                    return result;
                }

                ClearError();
                ExceptionDispatchInfo.Throw(failure);
            }

            return result;
        }

        internal SslState(SSLContext.ContextState context)
        {
            Context = context;
            VerifyDepth = context.VerifyDepth;
            VerifyMode = context.VerifyMode;
        }
    }

    internal sealed class Connection : SafeHandle
    {
        private readonly SSLContext context;
        private readonly ReferenceCountedOpenSslContext parentContext;
        private readonly bool _releaseParent;
        private GCHandle stateHandle;

        internal SslState State { get; }

        internal OpenSslInternalSession Session { get; }
        internal ExtendedOpenSslSession ExtendedSession { get; set; }
        private bool _sessionSet;

        internal void PrepareHandshake()
        {
            if (!_sessionSet && parentContext?.SessionContext() is { } context)
            {
                if (!context.SetSessionFromCache(this, Session, Session.PeerHost, Session.PeerPort))
                {
                    Session.PrepareHandshake();
                }

                _sessionSet = true;
            }
        }

        internal string EndpointIdentificationAlgorithm { get; set; }

        internal X509Certificate2[] LocalCertificates { get; set; }

        internal Exception PendingException { get; private set; }

        internal void InitHandshakeException(Exception cause)
        {
            if (PendingException == null)
            {
                PendingException = cause;
            }
            else
            {
                ThrowableUtil.AddSuppressed(PendingException, cause);
            }
        }

        internal Connection(SSLContext ctx, bool server, ReferenceCountedOpenSslContext parent = null,
            string peerHost = null, int peerPort = -1, bool releaseParent = true)
            : base(IntPtr.Zero, true)
        {
            context = ctx;
            Session = new OpenSslInternalSession(parent?.SessionContext(), peerHost, peerPort);
            bool retained = false;
            try
            {
                // Keep the managed context state alive as long as SSL_new holds the native context.
                ctx.DangerousAddRef(ref retained);
                SetHandle(SSL_new(ctx.DangerousGetHandle()));
                if (IsInvalid)
                {
                    throw new InvalidOperationException("cannot create new ssl");
                }

                State = new SslState(ctx.State);
                stateHandle = GCHandle.Alloc(State);
                if (SSL_set_ex_data(this, SSLContext.AppData.SslIndex, GCHandle.ToIntPtr(stateHandle)) != 1)
                {
                    throw new InvalidOperationException(GetLastError());
                }

                if (server)
                {
                    SSL_set_accept_state(this);
                }
                else
                {
                    SSL_set_connect_state(this);
                }

                if (parent != null && !parent.HasTlsv13Cipher)
                {
                    SetOptions(this, SSL_OP_NO_TLSV1_3);
                }

                State.Context.Engines.Add(handle, this);
                parentContext = parent;
                _releaseParent = releaseParent;
            }
            catch
            {
                if (retained && IsInvalid)
                {
                    ctx.DangerousRelease();
                }

                Dispose();
                throw;
            }
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            if (stateHandle.IsAllocated)
            {
                State.Context.Engines.Remove(handle);
                State.Task = null;
                stateHandle.Free();
            }

            SSL_free(handle);
            context.DangerousRelease();
            if (_releaseParent)
            {
                parentContext?.Release();
            }
            return true;
        }

        internal int HandshakeCount()
        {
            bool retained = false;
            try
            {
                DangerousAddRef(ref retained);
                IntPtr data = SSL_get_ex_data(handle, SSLContext.AppData.SslIndex);
                return data == IntPtr.Zero ? 0 : ((SslState)GCHandle.FromIntPtr(data).Target).HandshakeCount;
            }
            finally
            {
                if (retained)
                {
                    DangerousRelease();
                }
            }
        }
    }

    internal static Connection NewSSL(SSLContext ctx, bool server)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return new Connection(ctx, server);
    }

    internal static void FreeSSL(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        ssl.Dispose();
    }

    internal static string GetNextProtoNegotiated(Connection ssl)
    {
        SSL_get0_next_proto_negotiated(ssl, out IntPtr data, out uint length);
        string protocol = length == 0 ? null : Marshal.PtrToStringUTF8(data, checked((int)length));
        GC.KeepAlive(ssl);
        return protocol;
    }

    internal static string GetAlpnSelected(Connection ssl)
    {
        if (SSL_get0_alpn_selected == null)
        {
            return null;
        }

        SSL_get0_alpn_selected(ssl, out IntPtr data, out uint length);
        string protocol = length == 0 ? null : Marshal.PtrToStringUTF8(data, checked((int)length));
        GC.KeepAlive(ssl);
        return protocol;
    }

    internal static void EnableOcsp(Connection ssl)
    {
        const int SSL_CTRL_SET_TLSEXT_STATUS_REQ_TYPE = 65;
        if (SSL_ctrl(ssl, SSL_CTRL_SET_TLSEXT_STATUS_REQ_TYPE, new CLong(1), IntPtr.Zero).Value != 1)
        {
            throw new InvalidOperationException("SSL_set_tlsext_status_type() failed");
        }
    }

    internal static void SetOcspResponse(Connection ssl, byte[] response)
    {
        const int SSL_CTRL_SET_TLSEXT_STATUS_REQ_OCSP_RESP = 71;
        ArgumentNullException.ThrowIfNull(response);
        if (response.Length == 0)
        {
            return;
        }

        // OpenSSL owns the copy after a successful SSL_set_tlsext_status_ocsp_resp.
        IntPtr value = LibCrypto.Functions.CRYPTO_malloc((nuint)response.Length, IntPtr.Zero, 0);
        if (value == IntPtr.Zero)
        {
            throw new OutOfMemoryException();
        }

        try
        {
            Marshal.Copy(response, 0, value, response.Length);
            if (SSL_ctrl(ssl, SSL_CTRL_SET_TLSEXT_STATUS_REQ_OCSP_RESP, new CLong(response.Length), value).Value != 1)
            {
                throw new InvalidOperationException("SSL_set_tlsext_status_ocsp_resp() failed");
            }
        }
        catch
        {
            LibCrypto.Functions.CRYPTO_free(value, IntPtr.Zero, 0);
            throw;
        }
    }

    internal static byte[] GetOcspResponse(Connection ssl)
    {
        const int SSL_CTRL_GET_TLSEXT_STATUS_REQ_OCSP_RESP = 70;
        int length = checked((int)LibSsl.Functions.GetOcspResponse(ssl,
            SSL_CTRL_GET_TLSEXT_STATUS_REQ_OCSP_RESP, default, out IntPtr response).Value);
        if (response == IntPtr.Zero || length < 0)
        {
            return null;
        }

        byte[] bytes = new byte[length];
        Marshal.Copy(response, bytes, 0, length);
        GC.KeepAlive(ssl);
        return bytes;
    }

    internal static string GetSniHostname(Connection ssl)
    {
        string name = Marshal.PtrToStringUTF8(SSL_get_servername(ssl, 0));
        GC.KeepAlive(ssl);
        return name;
    }

    internal static void SetTlsExtHostName(Connection ssl, string host)
    {
        const int SSL_CTRL_SET_TLSEXT_HOSTNAME = 55;
        IntPtr name = Marshal.StringToCoTaskMemUTF8(host);
        try
        {
            if (SSL_ctrl(ssl, SSL_CTRL_SET_TLSEXT_HOSTNAME, default, name).Value != 1)
            {
                throw new InvalidOperationException(GetLastError());
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    internal static int GetMaxWrapOverhead(Connection ssl)
    {
        const int maxSealOverheadLength = 16 + 48 + 1 + 15 + 1 + 2 + 2 + 5;
        return GetVersionInt(ssl) >= 0x0304 ? maxSealOverheadLength + 1 : maxSealOverheadLength;
    }

    internal static int SetMode(Connection ssl, int mode)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return LibCrypto.BoringSsl
            ? unchecked((int)SSL_set_mode(ssl, (uint)mode))
            : (int)SSL_ctrl(ssl, SSL_CTRL_MODE, new CLong(mode), IntPtr.Zero).Value;
    }

    internal static int GetMode(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return LibCrypto.BoringSsl
            ? unchecked((int)SSL_get_mode(ssl))
            : (int)SSL_ctrl(ssl, SSL_CTRL_MODE, default, IntPtr.Zero).Value;
    }

    internal static int GetOptions(Connection ssl)
    {
        return unchecked((int)SSL_get_options(ssl));
    }

    internal static bool SetCipherSuites(Connection ssl, string ciphers, bool tlsv13)
    {
        if (string.IsNullOrEmpty(ciphers))
        {
            return false;
        }

        if (tlsv13 && LibCrypto.BoringSsl)
        {
            return true;
        }

        int result = tlsv13 ? SSL_set_ciphersuites(ssl, ciphers) : SSL_set_cipher_list(ssl, ciphers);
        if (result == 0)
        {
            throw new InvalidOperationException("Unable to configure permitted SSL ciphers (" + GetLastError() + ")");
        }

        return true;
    }

    internal static void ClearOptions(Connection ssl, int options)
    {
        SSL_clear_options(ssl, unchecked((uint)options));
    }

    internal static void SetOptions(Connection ssl, int options)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        SSL_set_options(ssl, unchecked((uint)options));
    }

    internal static int GetError(Connection ssl, int ret)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return SSL_get_error(ssl, ret);
    }

    internal static int IsInInit(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return SSL_in_init(ssl);
    }

    internal static SSLTask GetTask(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        SslState state = ssl.State;
        if (state.Task == null || state.TaskConsumed)
        {
            return null;
        }

        state.TaskConsumed = true;
        return state.Task;
    }

    internal static bool SetSession(Connection ssl, IntPtr session)
    {
        return SSL_set_session(ssl, session) == 1;
    }

    internal static bool IsSessionReused(Connection ssl)
    {
        return SSL_session_reused(ssl) == 1;
    }

    internal static int GetShutdown(Connection ssl)
    {
        return SSL_get_shutdown(ssl);
    }

    internal static byte[] GetPeerCertificate(Connection ssl)
    {
        IntPtr cert = SSL_get0_peer_certificate(ssl);
        if (cert == IntPtr.Zero)
        {
            return null;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int length = LibCrypto.Functions.i2d_X509(cert, ref buffer);
            if (length <= 0)
            {
                return null;
            }

            byte[] bytes = new byte[length];
            Marshal.Copy(buffer, bytes, 0, length);
            return bytes;
        }
        finally
        {
            LibCrypto.Functions.CRYPTO_free(buffer, IntPtr.Zero, 0);
            if (LibCrypto.BoringSsl)
            {
                LibCrypto.Functions.X509_free(cert);
            }

            GC.KeepAlive(ssl);
        }
    }

    internal static byte[][] GetPeerCertChain(Connection ssl)
    {
        IntPtr chain = SSL_get_peer_cert_chain(ssl);
        byte[][] certs = chain == IntPtr.Zero ? null : SSLContext.GetCerts(chain, LibCrypto.Functions.UntrustedCount(chain));
        GC.KeepAlive(ssl);
        return certs;
    }

    internal static bool SetCurvesList(Connection ssl, params string[] curves)
    {
        ArgumentNullException.ThrowIfNull(curves);
        if (curves.Length == 0)
        {
            throw new ArgumentException("At least one group is required.", nameof(curves));
        }

        return SetCurvesList0(ssl, string.Join(":", curves));
    }

    private static bool SetCurvesList0(Connection ssl, string curves)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        if (SSL_set1_groups_list != null)
        {
            return SSL_set1_groups_list(ssl, curves) == 1;
        }

        // OpenSSL 3 exposes SSL_set1_groups_list as an SSL_ctrl macro.
        const int SSL_CTRL_SET_GROUPS_LIST = 92;
        IntPtr names = Marshal.StringToCoTaskMemUTF8(curves);
        try
        {
            return SSL_ctrl(ssl, SSL_CTRL_SET_GROUPS_LIST, default, names).Value == 1;
        }
        finally
        {
            Marshal.FreeCoTaskMem(names);
        }
    }

    internal static string GetGroupName(Connection ssl)
    {
        if (SSL_get0_group_name == null)
        {
            return null;
        }

        string name = Marshal.PtrToStringUTF8(SSL_get0_group_name(ssl));
        GC.KeepAlive(ssl);
        return name;
    }

    internal static byte[] GetClientRandom(Connection ssl)
    {
        return GetRandom(ssl, SSL_get_client_random);
    }

    internal static byte[] GetServerRandom(Connection ssl)
    {
        return GetRandom(ssl, SSL_get_server_random);
    }

    private static byte[] GetRandom(Connection ssl, LibSsl.ReadRandom read)
    {
        nuint length = read(ssl, null, 0);
        var bytes = new byte[checked((int)length)];
        if (read(ssl, bytes, length) != length)
        {
            throw new InvalidOperationException("Unexpected TLS random length.");
        }

        return bytes;
    }

    internal static byte[] GetMasterKey(Connection ssl)
    {
        IntPtr session = SSL_get_session(ssl);
        if (session == IntPtr.Zero)
        {
            return null;
        }

        nuint length = SSL_SESSION_get_master_key(session, null, 0);
        var key = new byte[checked((int)length)];
        nuint written = SSL_SESSION_get_master_key(session, key, length);
        GC.KeepAlive(ssl);
        if (written != length)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException("Unexpected TLS master key length.");
        }

        return key;
    }

    internal static byte[] GetSessionId(Connection ssl)
    {
        IntPtr session = SSL_get_session(ssl);
        byte[] id = session == IntPtr.Zero ? null : SSLSession.GetSessionId(session);
        GC.KeepAlive(ssl);
        return id;
    }

    internal static long GetTime(Connection ssl)
    {
        IntPtr session = SSL_get_session(ssl);
        long time = session == IntPtr.Zero ? 0 : SSL_SESSION_get_time(session);
        GC.KeepAlive(ssl);
        return time;
    }

    internal static int ShutdownSSL(Connection ssl)
    {
        return ssl.State.CheckCallback(ssl, SSL_shutdown(ssl));
    }

    internal static int DoHandshake(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        ssl.PrepareHandshake();
        return ssl.State.CheckCallback(ssl, SSL_do_handshake(ssl));
    }

    internal static string GetCipherForSSL(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        bool retained = false;
        try
        {
            ssl.DangerousAddRef(ref retained);
            IntPtr cipher = SSL_get_current_cipher(ssl.DangerousGetHandle());
            return Marshal.PtrToStringUTF8(SSL_CIPHER_get_name(cipher));
        }
        finally
        {
            if (retained)
            {
                ssl.DangerousRelease();
            }
        }
    }

    internal static string GetVersion(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return Marshal.PtrToStringUTF8(SSL_get_version(ssl));
    }

    internal static string[] GetCiphers(Connection ssl)
    {
        return ReadCiphers(ssl, false);
    }

    internal static string[] AuthenticationMethods(Connection ssl)
    {
        return ReadCiphers(ssl, true);
    }

    private static string[] ReadCiphers(Connection ssl, bool authenticationMethods)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        bool retained = false;
        try
        {
            ssl.DangerousAddRef(ref retained);
            IntPtr ciphers = SSL_get_ciphers(ssl);
            int count = LibCrypto.Functions.UntrustedCount(ciphers);
            if (count <= 0)
            {
                return authenticationMethods ? Array.Empty<string>() : null;
            }

            string[] values = new string[count];
            for (int i = 0; i < count; i++)
            {
                IntPtr cipher = LibCrypto.Functions.UntrustedValue(ciphers, i);
                values[i] = authenticationMethods
                    ? SSLContext.CipherAuthenticationMethod(cipher)
                    : Marshal.PtrToStringUTF8(SSL_CIPHER_get_name(cipher));
            }

            return values;
        }
        finally
        {
            if (retained)
            {
                ssl.DangerousRelease();
            }
        }
    }

    internal static string[] GetSigAlgs(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        if (LibCrypto.BoringSsl)
        {
            int length = checked((int)SSL_get0_peer_verify_algorithms(ssl, out var schemes));
            var names = new List<string>(length);
            for (int i = 0; i < length; i++)
            {
                ushort scheme = unchecked((ushort)Marshal.ReadInt16(schemes, i * sizeof(ushort)));
                var name = SSL_get_signature_algorithm_name(scheme, 0);
                if (name != IntPtr.Zero)
                {
                    names.Add(Marshal.PtrToStringUTF8(name));
                }
            }

            GC.KeepAlive(ssl);
            return names.Count == 0 ? null : names.ToArray();
        }

        int count = SSL_get_sigalgs(ssl, 0, out _, IntPtr.Zero, out _, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0)
        {
            return null;
        }

        string[] algorithms = new string[count];
        for (int i = 0; i < count; i++)
        {
            SSL_get_sigalgs(ssl, i, out int sign, IntPtr.Zero, out int signHash, IntPtr.Zero, IntPtr.Zero);
            // Ed25519, Ed448 and RSA-PSS have no combined signature and hash NID.
            IntPtr name = LibCrypto.Functions.OBJ_nid2ln(signHash == 0 ? sign : signHash);
            if (name == IntPtr.Zero)
            {
                return null;
            }

            algorithms[i] = Marshal.PtrToStringUTF8(name);
        }

        return algorithms;
    }

    internal static int GetVersionInt(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return SSL_version(ssl);
    }

    internal static int SetVerifyConfig(ref int verifyMode, ref int verifyDepth, int level, int depth)
    {
        const int SSL_VERIFY_NONE = 0;
        const int SSL_VERIFY_PEER = 1;
        const int SSL_VERIFY_FAIL_IF_NO_PEER_CERT = 2;

        if (depth >= 0)
        {
            verifyDepth = depth;
        }

        if (level != SSL_CVERIFY_IGNORED)
        {
            verifyMode = level switch
            {
                SSL_CVERIFY_NONE => SSL_CVERIFY_NONE,
                SSL_CVERIFY_OPTIONAL => SSL_CVERIFY_OPTIONAL,
                _ => SSL_CVERIFY_REQUIRED
            };
        }

        return verifyMode switch
        {
            SSL_CVERIFY_NONE => SSL_VERIFY_NONE,
            SSL_CVERIFY_OPTIONAL => SSL_VERIFY_PEER,
            _ => SSL_VERIFY_PEER | SSL_VERIFY_FAIL_IF_NO_PEER_CERT
        };
    }

    internal static void SetVerify(Connection ssl, int level, int depth)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        bool retained = false;
        try
        {
            ssl.DangerousAddRef(ref retained);
            SslState state = ssl.State;
            int mode = SetVerifyConfig(ref state.VerifyMode, ref state.VerifyDepth, level, depth);
            SSL_set_verify(ssl, mode, IntPtr.Zero);
            SSL_set_verify_depth(ssl, state.VerifyDepth);
        }
        finally
        {
            if (retained)
            {
                ssl.DangerousRelease();
            }
        }
    }

    internal static int GetHandshakeCount(Connection ssl)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        return ssl.HandshakeCount();
    }

    internal static int Version()
    {
        return unchecked((int)LibCrypto.Functions.OpenSSL_version_num().Value);
    }

    internal static string VersionString()
    {
        return Marshal.PtrToStringUTF8(LibCrypto.Functions.OpenSSL_version(OPENSSL_VERSION));
    }

    internal static ByteBufferBio BioNewByteBuffer(Connection ssl, int nonApplicationBufferSize)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        if (nonApplicationBufferSize <= 0)
        {
            throw new ArgumentException("nonApplicationBufferSize must be > 0");
        }

        IntPtr bio = ByteBufferBioMethods.NewBio();
        if (bio == IntPtr.Zero)
        {
            throw new InvalidOperationException("BIO_new failed");
        }

        try
        {
            ByteBufferBio data = ByteBufferBioMethods.GetData(bio);
            if (data == null)
            {
                throw new InvalidOperationException("BIO_get_data failed");
            }

            data.Allocate(nonApplicationBufferSize);
            SSL_set_bio(ssl, bio, bio);
            return data;
        }
        catch
        {
            FreeBIO(bio);
            throw;
        }
    }

    internal static void BioSetFd(Connection ssl, int fd)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        // The dynamic OpenSSL implementation is a no-op.
    }

    internal static void BioSetByteBuffer(ByteBufferBio bioAddress, Memory<byte> bufferAddress,
        int maxUsableBytes, bool isSSLWriteSink)
    {
        ArgumentNullException.ThrowIfNull(bioAddress);
        bioAddress.SetByteBuffer(bufferAddress, maxUsableBytes, isSSLWriteSink);
    }

    internal static void BioClearByteBuffer(ByteBufferBio bioAddress)
    {
        bioAddress?.ClearByteBuffer();
    }

    internal static int BioFlushByteBuffer(ByteBufferBio bioAddress)
    {
        return bioAddress?.FlushByteBuffer() ?? 0;
    }

    internal static int BioLengthByteBuffer(ByteBufferBio bioAddress)
    {
        ArgumentNullException.ThrowIfNull(bioAddress);
        return bioAddress.LengthByteBuffer();
    }

    internal static int BioLengthNonApplication(ByteBufferBio bioAddress)
    {
        ArgumentNullException.ThrowIfNull(bioAddress);
        return bioAddress.LengthNonApplication();
    }

    internal static int SslPending(Connection ssl)
    {
        return ssl == null ? 0 : SSL_pending(ssl);
    }

    internal static int WriteToSSL(Connection ssl, ReadOnlySpan<byte> wbuf, int wlen)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        ref byte first = ref MemoryMarshal.GetReference(wbuf);
        if (Unsafe.IsNullRef(ref first))
        {
            throw new ArgumentNullException(nameof(wbuf));
        }

        if (wlen < 0)
        {
            throw new ArgumentException("wlen must be >= 0");
        }

        if (wlen > wbuf.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(wlen));
        }

        return ssl.State.CheckCallback(ssl, SSL_write(ssl, ref first, wlen));
    }

    internal static int ReadFromSSL(Connection ssl, Span<byte> rbuf, int rlen)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        ref byte first = ref MemoryMarshal.GetReference(rbuf);
        if (Unsafe.IsNullRef(ref first))
        {
            throw new ArgumentNullException(nameof(rbuf));
        }

        if (rlen < 0)
        {
            throw new ArgumentException("rlen must be >= 0");
        }

        if (rlen > rbuf.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(rlen));
        }

        return ssl.State.CheckCallback(ssl, SSL_read(ssl, ref first, rlen));
    }

    internal static IntPtr NewMemBIO()
    {
        IntPtr bio = LibCrypto.Functions.BIO_new(LibCrypto.Functions.BIO_s_mem());
        if (bio == IntPtr.Zero)
        {
            throw new InvalidOperationException("Create BIO failed");
        }

        return bio;
    }

    internal static int BioWrite(IntPtr bioAddress, ReadOnlySpan<byte> wbufAddress, int wlen)
    {
        if (bioAddress == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(bioAddress));
        }

        ref byte first = ref MemoryMarshal.GetReference(wbufAddress);
        if (Unsafe.IsNullRef(ref first))
        {
            throw new ArgumentNullException(nameof(wbufAddress));
        }

        if (wlen < 0)
        {
            throw new ArgumentException("wlen must be >= 0");
        }

        if (wlen > wbufAddress.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(wlen));
        }

        return LibCrypto.Functions.BIO_write(bioAddress, ref first, wlen);
    }

    internal static void FreeBIO(IntPtr bio)
    {
        if (bio != IntPtr.Zero)
        {
            LibCrypto.Functions.BIO_free(bio);
        }
    }

    internal sealed class PrivateKey : SafeHandle
    {
        internal PrivateKey(IntPtr key) : base(IntPtr.Zero, true)
        {
            SetHandle(key);
        }

        internal PrivateKey(IntPtr bio, byte[] password) : base(IntPtr.Zero, true)
        {
            const int BIO_CTRL_RESET = 1;
            SetHandle(LibCrypto.Functions.PEM_read_bio_PrivateKey(bio, IntPtr.Zero,
                SSLContext.PasswordCallbackAddress, password));
            LibCrypto.Functions.BIO_ctrl(bio, BIO_CTRL_RESET, default, IntPtr.Zero);
            if (IsInvalid)
            {
                string error = GetLastError();
                ClearError();
                throw new InvalidOperationException("Unable to load certificate key (" + error + ")");
            }
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            LibCrypto.Functions.EVP_PKEY_free(handle);
            return true;
        }
    }

    internal static PrivateKey LoadPrivateKeyFromEngine(string keyId, string password)
    {
        var engine = OpenSsl.Engine ?? throw new NotSupportedException("No OpenSSL engine is configured.");
        return engine.LoadPrivateKey(keyId, password);
    }

    internal static PrivateKey ParsePrivateKey(IntPtr privateKeyBio, string password)
    {
        if (privateKeyBio == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(privateKeyBio));
        }

        if (password == null)
        {
            return new PrivateKey(privateKeyBio, null);
        }

        // JNI GetStringUTFChars supplies NUL-terminated modified UTF-8 without a length prefix.
        byte[] bytes = new byte[checked(password.Length * 3 + 1)];
        try
        {
            ByteBufOutputStream.WriteModifiedUtf8(password, bytes, 0);
            return new PrivateKey(privateKeyBio, bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static void FreePrivateKey(PrivateKey privateKey)
    {
        privateKey?.Dispose();
    }

    internal sealed class X509Chain : SafeHandle
    {
        internal X509Chain() : base(IntPtr.Zero, true)
        {
            SetHandle(LibCrypto.Functions.OPENSSL_sk_new_null());
            if (IsInvalid)
            {
                throw new OutOfMemoryException("Unable to allocate memory for certificate chain");
            }
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            LibCrypto.Functions.OPENSSL_sk_pop_free(handle, LibCrypto.Functions.X509FreeAddress);
            return true;
        }
    }

    internal static bool CheckPemEnd()
    {
        const uint ERR_LIB_PEM = 9;
        const uint PEM_R_NO_START_LINE = 108;
        nuint error = LibCrypto.Functions.ERR_peek_error().Value;
        if (error == 0)
        {
            return true;
        }

        // ERR_GET_LIB, ERR_GET_REASON and PEM_R_NO_START_LINE differ between the two ABIs.
        if (LibCrypto.BoringSsl
                ? (error >> 24) != ERR_LIB_PEM || (error & 0xfff) != 110
                : (error >> 23) != ERR_LIB_PEM || (error & 0x7fffff) != PEM_R_NO_START_LINE)
        {
            return false;
        }

        ClearError();
        return true;
    }

    internal static X509Chain ParseX509Chain(IntPtr x509ChainBio)
    {
        if (x509ChainBio == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(x509ChainBio));
        }

        X509Chain chain = null;
        IntPtr cert = IntPtr.Zero;
        try
        {
            chain = new X509Chain();
            while ((cert = LibCrypto.Functions.PEM_read_bio_X509(x509ChainBio,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)) != IntPtr.Zero)
            {
                if (LibCrypto.Functions.OPENSSL_sk_push(chain, cert) <= 0)
                {
                    throw new InvalidOperationException("No Certificate specified or invalid format");
                }

                cert = IntPtr.Zero;
            }

            if (!CheckPemEnd())
            {
                throw new InvalidOperationException("Invalid format (" + GetLastError() + ")");
            }

            return chain;
        }
        catch
        {
            ClearError();
            FreeX509Chain(chain);
            LibCrypto.Functions.X509_free(cert);
            throw;
        }
    }

    internal static void FreeX509Chain(X509Chain x509Chain)
    {
        x509Chain?.Dispose();
    }

    internal static void AddCredential(Connection ssl, SSLCredential credential)
    {
        if (SSL_add1_credential == null)
        {
            throw new NotSupportedException("SSL_CREDENTIAL API not available.");
        }

        ArgumentNullException.ThrowIfNull(ssl);
        ArgumentNullException.ThrowIfNull(credential);
        if (SSL_add1_credential(ssl, credential) == 0)
        {
            throw new InvalidOperationException("Failed to add credential to SSL");
        }
    }

    internal static void SetKeyMaterial(Connection ssl, X509Chain chain, PrivateKey key)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        ArgumentNullException.ThrowIfNull(chain);

        const int SSL_CTRL_CHAIN = 88;
        bool retained = false;
        try
        {
            // Each borrowed stack entry must stay alive until OpenSSL takes its own reference.
            chain.DangerousAddRef(ref retained);
            int numCerts = LibCrypto.Functions.OPENSSL_sk_num(chain);
            InvalidOperationException pending = null;
            if (numCerts <= 0 || SSL_use_certificate(ssl, LibCrypto.Functions.OPENSSL_sk_value(chain, 0)) <= 0)
            {
                // tcn_Throw records a pending JNI exception and the native function continues.
                pending = KeyMaterialError("Error setting certificate");
            }

            if (key != null)
            {
                if (SSL_use_PrivateKey(ssl, key) <= 0)
                {
                    throw KeyMaterialError("Error setting private key");
                }

                if (SSL_check_private_key(ssl) <= 0)
                {
                    throw KeyMaterialError("Private key does not match the certificate public key");
                }
            }

            // TLS 1.3 can request the same material again after a HelloRetryRequest.
            if (SSL_ctrl(ssl, SSL_CTRL_CHAIN, default, IntPtr.Zero).Value != 1)
            {
                int error = GetLastErrorNumber();
                if (error == 0)
                {
                    throw new InvalidOperationException("Could not clear certificate chain (unknown)");
                }

                string message = GetErrorString(unchecked((uint)error));
                ClearError();
                throw new InvalidOperationException("Could not clear certificate chain (" + message + ")");
            }

            for (int i = 1; i < numCerts; i++)
            {
                IntPtr cert = LibCrypto.Functions.OPENSSL_sk_value(chain, i);
                if (SSL_ctrl(ssl, SSL_CTRL_CHAIN_CERT, new CLong(1), cert).Value != 1)
                {
                    throw KeyMaterialError("Could not add certificate to chain");
                }
            }

            if (pending != null)
            {
                throw pending;
            }
        }
        finally
        {
            if (retained)
            {
                chain.DangerousRelease();
            }
        }
    }

    [Obsolete("Use SetKeyMaterial instead.")]
    internal static void SetKeyMaterialClientSide(Connection ssl, ref IntPtr certOut, ref IntPtr keyOut,
        X509Chain chain, PrivateKey key)
    {
        ArgumentNullException.ThrowIfNull(ssl);
        if (chain == null || key == null)
        {
            return;
        }

        bool chainRetained = false;
        bool keyRetained = false;
        try
        {
            chain.DangerousAddRef(ref chainRetained);
            int numCerts = LibCrypto.Functions.OPENSSL_sk_num(chain);
            if (numCerts <= 0)
            {
                return;
            }

            key.DangerousAddRef(ref keyRetained);
            // The callback returns the leaf separately. Only add the remaining certificates.
            for (int i = 1; i < numCerts; i++)
            {
                IntPtr cert = LibCrypto.Functions.OPENSSL_sk_value(chain, i);
                if (SSL_ctrl(ssl, SSL_CTRL_CHAIN_CERT, new CLong(1), cert).Value <= 0)
                {
                    throw KeyMaterialError("Could not add certificate to chain");
                }
            }

            IntPtr leaf = LibCrypto.Functions.OPENSSL_sk_value(chain, 0);
            if (LibCrypto.Functions.X509_up_ref(leaf) < 1)
            {
                throw KeyMaterialError("Could not add certificate");
            }

            IntPtr privateKey = key.DangerousGetHandle();
            if (LibCrypto.Functions.EVP_PKEY_up_ref(privateKey) < 1)
            {
                LibCrypto.Functions.X509_free(leaf);
                throw KeyMaterialError("Could not add private key");
            }

            certOut = leaf;
            keyOut = privateKey;
        }
        finally
        {
            if (keyRetained)
            {
                key.DangerousRelease();
            }

            if (chainRetained)
            {
                chain.DangerousRelease();
            }
        }
    }

    private static InvalidOperationException KeyMaterialError(string message)
    {
        string error = GetLastError();
        ClearError();
        return new InvalidOperationException(message + " (" + error + ")");
    }

    internal static string GetLastError()
    {
        return GetErrorString((long)LibCrypto.Functions.ERR_get_error().Value);
    }

    internal static int GetLastErrorNumber()
    {
        return unchecked((int)LibCrypto.Functions.ERR_get_error().Value);
    }

    internal static string GetErrorString(long number)
    {
        byte[] buffer = new byte[ERR_LEN];
        CULong code = OperatingSystem.IsWindows()
            ? new CULong(unchecked((uint)number))
            : new CULong(unchecked((nuint)number));
        LibCrypto.Functions.ERR_error_string_n(code, buffer, ERR_LEN);
        return Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
    }

    internal static void ClearError()
    {
        LibCrypto.Functions.ERR_clear_error();
    }
}
