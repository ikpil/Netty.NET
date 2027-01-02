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
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static Netty.NET.Handler.Ssl.Tcnative.CertificateVerifier;
using static Netty.NET.Handler.Ssl.Tcnative.LibSsl.Functions;
using static Netty.NET.Handler.Ssl.Tcnative.SSL;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal sealed class SSLContext : SafeHandle
{
    private const int SSL_CTRL_MODE = 33;
    private const int SSL_CTRL_SET_SESS_CACHE_SIZE = 42;
    private const int SSL_CTRL_GET_SESS_CACHE_SIZE = 43;
    private const int SSL_CTRL_SET_SESS_CACHE_MODE = 44;
    private const int SSL_CTRL_GET_SESS_CACHE_MODE = 45;
    private const int SSL_CTRL_SET_DH_AUTO = 118;
    private const int SSL_DEFAULT_CACHE_SIZE = 256;
    private const int SSL_CB_HANDSHAKE_START = 0x10;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PasswordCallback(IntPtr buffer, int size, int verify, IntPtr password);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void InfoCallback(IntPtr ssl, int where, int result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VerifyCallback(IntPtr store, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CertificateCallback(IntPtr ssl, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CertificateRequestedCallback(IntPtr ssl, ref IntPtr certOut, ref IntPtr keyOut);

    private static readonly CertificateRequestedCallback RequestCertificate = CertRequested;
    private static readonly CertificateCallback SelectCertificate = CertificateCb;
    private static readonly VerifyCallback CustomVerify = SslCertCustomVerify;
    private static readonly VerifyCallback VerifyCertificate = SslCertVerify;
    private static readonly PasswordCallback Password = SslPasswordCallback;
    internal static readonly IntPtr PasswordCallbackAddress = Marshal.GetFunctionPointerForDelegate(Password);
    private static readonly InfoCallback Info = SslInfoCallback;

    internal sealed class ContextState
    {
        internal readonly int Protocol;
        internal byte[] NextProtoData;
        internal byte[] AlpnProtoData;
        // tcnative 2.0.85 leaves this zero-initialized even when setAlpnProtos0 receives a fallback.
        internal readonly int AlpnSelectorFailureBehavior = SSL_SELECTOR_FAILURE_NO_ADVERTISE;
        internal readonly int Mode;
        internal readonly OpenSslEngineMap Engines = new();
        internal readonly byte[] ContextId = new byte[20];
        internal readonly ReaderWriterLockSlim Mutex = new ReaderWriterLockSlim();
        internal ISSLSessionCache SessionCache;
        internal Func<SSL.Connection, string, bool> SniHostnameMatcher;
        internal ICertificateCallback CertificateCallback;
        internal ICertificateRequestedCallback CertRequestedCallback;
        internal IAsyncSSLPrivateKeyMethod PrivateKeyMethod;
        // Keep native callback targets alive until SSL_CTX_free.
        internal List<Delegate> CompressionCallbacks;
        internal bool UseTasks;
        internal CertificateVerifier Verifier;
        internal int VerifyDepth = 100;
        internal int VerifyMode = SSL_CVERIFY_NONE;

        internal ContextState(int protocol, int mode)
        {
            Protocol = protocol;
            Mode = mode;
        }
    }

    // tcn_init_app_state_idx reserves two indices per class and uses the second.
    internal static class AppData
    {
        internal static readonly int SslIndex = NewIndex(0);
        internal static readonly int ContextIndex = NewIndex(1);

        private static int NewIndex(int type)
        {
            int index = -1;
            for (int i = 0; i < 2; i++)
            {
                index = LibCrypto.Functions.CRYPTO_get_ex_new_index(type, default, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (index < 0)
                {
                    throw new InvalidOperationException(GetLastError());
                }
            }

            return index;
        }
    }

    private GCHandle stateHandle;

    internal ContextState State => (ContextState)stateHandle.Target;

    private SSLContext() : base(IntPtr.Zero, true)
    {
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    private static int SslPasswordCallback(IntPtr buffer, int size, int verify, IntPtr password)
    {
        if (buffer == IntPtr.Zero || password == IntPtr.Zero || size <= 0)
        {
            return 0;
        }

        int length = 0;
        while (length < size - 1)
        {
            byte value = Marshal.ReadByte(password, length);
            if (value == 0)
            {
                break;
            }

            Marshal.WriteByte(buffer, length++, value);
        }

        Marshal.WriteByte(buffer, length, 0);
        return length;
    }

    private static void SslInfoCallback(IntPtr ssl, int where, int result)
    {
        if ((where & SSL_CB_HANDSHAKE_START) != 0)
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data != IntPtr.Zero && GCHandle.FromIntPtr(data).Target is SslState state)
            {
                state.HandshakeCount++;
            }
        }
    }

    internal static SSLContext Make(int protocol, int mode)
    {
        var ctx = new SSLContext();
        try
        {
            IntPtr method = mode switch
            {
                SSL_MODE_CLIENT => TLS_client_method(),
                SSL_MODE_SERVER => TLS_server_method(),
                _ => TLS_method()
            };
            ctx.SetHandle(SSL_CTX_new(method));
            if (ctx.IsInvalid)
            {
                throw new InvalidOperationException("Failed to initialize SSL_CTX (" + GetLastError() + ")");
            }

            var state = new ContextState(protocol, mode);
            ctx.stateHandle = GCHandle.Alloc(state);

            // SSL_OP_NO_SSLv2, SINGLE_DH_USE and SINGLE_ECDH_USE are zero in OpenSSL 3.
            if ((protocol & SSL_PROTOCOL_SSLV3) == 0)
            {
                SSL_CTX_set_options(ctx, (ulong)(SSL_OP_NO_SSLV3));
            }

            if ((protocol & SSL_PROTOCOL_TLSV1) == 0)
            {
                SSL_CTX_set_options(ctx, SSL_OP_NO_TLSV1);
            }

            if ((protocol & SSL_PROTOCOL_TLSV1_1) == 0)
            {
                SSL_CTX_set_options(ctx, SSL_OP_NO_TLSV1_1);
            }

            if ((protocol & SSL_PROTOCOL_TLSV1_2) == 0)
            {
                SSL_CTX_set_options(ctx, SSL_OP_NO_TLSV1_2);
            }

            SSL_CTX_set_options(ctx, (ulong)(SSL_OP_NO_COMPRESSION));
            SSL_CTX_set_options(ctx, (ulong)(SSL_OP_NO_SESSION_RESUMPTION_ON_RENEGOTIATION));
            SSL_CTX_clear_options(ctx, (ulong)(SSL_OP_ALLOW_UNSAFE_LEGACY_RENEGOTIATION | SSL_OP_LEGACY_SERVER_CONNECT));
            Control(ctx, SSL_CTRL_MODE, SSL_MODE_RELEASE_BUFFERS | SSL_MODE_AUTO_RETRY);
            Control(ctx, SSL_CTRL_SET_SESS_CACHE_SIZE, SSL_DEFAULT_CACHE_SIZE);
            Control(ctx, SSL_CTRL_SET_SESS_CACHE_MODE, SSL_SESS_CACHE_OFF);
            SSL_CTX_set_timeout(ctx, new CLong(14400));

            byte[] host = Encoding.ASCII.GetBytes("_default_:443");
            LibCrypto.Functions.EVP_Digest(host, (nuint)host.Length, state.ContextId, IntPtr.Zero,
                LibCrypto.Functions.EVP_sha1(), IntPtr.Zero);

            if (mode != SSL_MODE_CLIENT)
            {
                Control(ctx, SSL_CTRL_SET_DH_AUTO, 1);
            }

            SSL_CTX_set_default_passwd_cb(ctx, PasswordCallbackAddress);
            SSL_CTX_set_default_passwd_cb_userdata(ctx, IntPtr.Zero);
            SSL_CTX_set_info_callback(ctx, Marshal.GetFunctionPointerForDelegate(Info));

            if (SSL_CTX_set_ex_data(ctx, AppData.ContextIndex, GCHandle.ToIntPtr(ctx.stateHandle)) != 1)
            {
                throw new InvalidOperationException(GetLastError());
            }

            return ctx;
        }
        catch
        {
            ctx.Dispose();
            throw;
        }
    }

    protected override bool ReleaseHandle()
    {
        SSL_CTX_free(handle);
        if (stateHandle.IsAllocated)
        {
            State.PrivateKeyMethod = null;
            State.CertificateCallback = null;
            State.CertRequestedCallback = null;
            State.Verifier = null;
            State.Mutex.Dispose();
            stateHandle.Free();
        }

        return true;
    }

    internal static int Free(SSLContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.Dispose();
        return 0;
    }

    private static long Control(SSLContext ctx, int command, int value)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return SSL_CTX_ctrl(ctx, command, new CLong(value), IntPtr.Zero).Value;
    }

    internal static void SetVerify(SSLContext ctx, int level, int depth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            ContextState state = ctx.State;
            int mode = SetVerifyConfig(ref state.VerifyMode, ref state.VerifyDepth, level, depth);
            SSL_CTX_set_verify(ctx, mode, IntPtr.Zero);
            SSL_CTX_set_verify_depth(ctx, state.VerifyDepth);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    internal static bool SetCACertificateBio(SSLContext ctx, IntPtr certs)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            if (certs == IntPtr.Zero || ctx.State.Mode == SSL_MODE_CLIENT)
            {
                return false;
            }

            int count = 0;
            IntPtr cert;
            while ((cert = LibCrypto.Functions.PEM_read_bio_X509(certs,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)) != IntPtr.Zero)
            {
                try
                {
                    if (SSL_CTX_add_client_CA(ctx, cert) != 1)
                    {
                        return false;
                    }

                    count++;
                }
                finally
                {
                    // SSL_CTX_add_client_CA copies only the subject name.
                    LibCrypto.Functions.X509_free(cert);
                }
            }

            return CheckPemEnd() && count > 0;
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AlpnSelectCallback(IntPtr ssl, out IntPtr output, out byte outputLength,
        IntPtr input, uint inputLength, IntPtr argument);

    private static readonly AlpnSelectCallback SelectAlpn = AlpnSelectProto;

    private static byte[] ProtocolsToWireFormat(IList<string> protocols)
    {
        const int MAX_ALPN_NPN_PROTO_SIZE = 65535;
        using var output = new MemoryStream();
        foreach (string protocol in protocols)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(protocol);
            if (bytes.Length <= MAX_ALPN_NPN_PROTO_SIZE)
            {
                output.WriteByte(unchecked((byte)bytes.Length));
                output.Write(bytes);
            }
        }

        return output.ToArray();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextProtosCallback(IntPtr ssl, out IntPtr output, out uint length, IntPtr argument);

    private static readonly NextProtosCallback AdvertiseNextProtos = NextProtos;
    private static readonly AlpnSelectCallback SelectNpn = SelectNextProtocol;

    internal static void SetTmpDHLength(SSLContext ctx, int length)
    {
        // tcnative compiles out the callback on OpenSSL 3. BoringSSL's setter is a no-op.
        if (LibCrypto.BoringSsl && length is not (512 or 1024 or 2048 or 4096))
        {
            throw new ArgumentException($"Unsupported length {length}", nameof(length));
        }
    }

    internal static void SetNpnProtos(SSLContext ctx, IList<string> protocols, int selectorFailureBehavior)
    {
        SetNpnProtos0(ctx, ProtocolsToWireFormat(protocols), selectorFailureBehavior);
    }

    private static void SetNpnProtos0(SSLContext ctx, byte[] protocols, int selectorFailureBehavior)
    {
        if (SSL_CTX_set_next_proto_select_cb == null || SSL_CTX_set_next_protos_advertised_cb == null
            || SSL_get0_next_proto_negotiated == null)
        {
            throw new NotSupportedException("NPN is unavailable in this TLS library.");
        }

        // OpenSSL reads the advertised list after the callback returns.
        var supported = GC.AllocateArray<byte>(protocols.Length, pinned: true);
        protocols.CopyTo(supported, 0);
        ctx.State.NextProtoData = supported;
        IntPtr argument = GCHandle.ToIntPtr(ctx.stateHandle);
        if (ctx.State.Mode == SSL_MODE_CLIENT)
        {
            SSL_CTX_set_next_proto_select_cb(ctx, Marshal.GetFunctionPointerForDelegate(SelectNpn), argument);
        }
        else
        {
            SSL_CTX_set_next_protos_advertised_cb(ctx, Marshal.GetFunctionPointerForDelegate(AdvertiseNextProtos), argument);
        }
    }

    private static int NextProtos(IntPtr ssl, out IntPtr output, out uint length, IntPtr argument)
    {
        try
        {
            var state = (ContextState)GCHandle.FromIntPtr(argument).Target;
            output = Marshal.UnsafeAddrOfPinnedArrayElement(state.NextProtoData, 0);
            length = (uint)state.NextProtoData.Length;
            return 0;
        }
        catch (Exception)
        {
            output = IntPtr.Zero;
            length = 0;
            return 2;
        }
    }

    private static int SelectNextProtocol(IntPtr ssl, out IntPtr output, out byte outputLength,
        IntPtr input, uint inputLength, IntPtr argument)
    {
        try
        {
            var state = (ContextState)GCHandle.FromIntPtr(argument).Target;
            // tcnative 2.0.85 leaves next_selector_failure_behavior zero-initialized.
            return SelectNextProto(out output, out outputLength, input, checked((int)inputLength),
                state.NextProtoData, SSL_SELECTOR_FAILURE_NO_ADVERTISE);
        }
        catch (Exception)
        {
            output = IntPtr.Zero;
            outputLength = 0;
            return 2;
        }
    }

    internal static void SetAlpnProtos(SSLContext ctx, IList<string> protocols, int selectorFailureBehavior)
    {
        SetAlpnProtos0(ctx, ProtocolsToWireFormat(protocols), selectorFailureBehavior);
    }

    private static void SetAlpnProtos0(SSLContext ctx, byte[] protocols, int selectorFailureBehavior)
    {
        if (SSL_CTX_set_alpn_protos == null || SSL_CTX_set_alpn_select_cb == null)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.State.Mode == SSL_MODE_CLIENT)
        {
            SSL_CTX_set_alpn_protos(ctx, protocols, (uint)protocols.Length);
        }
        else
        {
            // The fallback pointer must remain valid after the callback returns.
            var supported = GC.AllocateArray<byte>(protocols.Length, pinned: true);
            protocols.CopyTo(supported, 0);
            ctx.State.AlpnProtoData = supported;
            SSL_CTX_set_alpn_select_cb(ctx, Marshal.GetFunctionPointerForDelegate(SelectAlpn),
                GCHandle.ToIntPtr(ctx.stateHandle));
        }
    }

    private static int AlpnSelectProto(IntPtr ssl, out IntPtr output, out byte outputLength,
        IntPtr input, uint inputLength, IntPtr argument)
    {
        const int SSL_TLSEXT_ERR_ALERT_FATAL = 2;
        try
        {
            var state = (ContextState)GCHandle.FromIntPtr(argument).Target;
            return SelectNextProto(out output, out outputLength, input, checked((int)inputLength),
                state.AlpnProtoData, state.AlpnSelectorFailureBehavior);
        }
        catch (Exception)
        {
            output = IntPtr.Zero;
            outputLength = 0;
            return SSL_TLSEXT_ERR_ALERT_FATAL;
        }
    }

    private static int SelectNextProto(out IntPtr output, out byte outputLength, IntPtr input, int inputLength,
        byte[] supported, int failureBehavior)
    {
        const int SSL_TLSEXT_ERR_OK = 0;
        const int SSL_TLSEXT_ERR_NOACK = 3;
        int lastSupported = -1;
        output = IntPtr.Zero;
        outputLength = 0;
        for (int i = 0; i < supported.Length;)
        {
            byte targetLength = supported[i++];
            if (targetLength > supported.Length - i)
            {
                return SSL_TLSEXT_ERR_NOACK;
            }

            lastSupported = i;
            for (int offset = 0; offset < inputLength;)
            {
                byte length = Marshal.ReadByte(input, offset++);
                if (length > inputLength - offset)
                {
                    break;
                }

                if (length == targetLength)
                {
                    int index = 0;
                    while (index < length && supported[i + index] == Marshal.ReadByte(input, offset + index))
                    {
                        index++;
                    }

                    if (index == length)
                    {
                        output = input + offset;
                        outputLength = length;
                        return SSL_TLSEXT_ERR_OK;
                    }
                }

                offset += length;
            }

            i += targetLength;
        }

        if (failureBehavior == SSL_SELECTOR_FAILURE_CHOOSE_MY_LAST_PROTOCOL && lastSupported >= 0)
        {
            output = Marshal.UnsafeAddrOfPinnedArrayElement(supported, lastSupported);
            outputLength = supported[lastSupported - 1];
            return SSL_TLSEXT_ERR_OK;
        }

        return SSL_TLSEXT_ERR_NOACK;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ServerNameCallback(IntPtr ssl, IntPtr alert, IntPtr argument);

    private static readonly ServerNameCallback ServerName = MatchServerName;

    internal static void SetSniHostnameMatcher(SSLContext ctx, Func<SSL.Connection, string, bool> matcher)
    {
        const int SSL_CTRL_SET_TLSEXT_SERVERNAME_CB = 53;
        const int SSL_CTRL_SET_TLSEXT_SERVERNAME_ARG = 54;
        var callback = matcher == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(ServerName);
        var argument = matcher == null ? IntPtr.Zero : GCHandle.ToIntPtr(ctx.stateHandle);
        bool installed = LibCrypto.BoringSsl
            ? SSL_CTX_set_tlsext_servername_arg(ctx, argument) == 1
              && SSL_CTX_set_tlsext_servername_callback(ctx, callback) == 1
            : SSL_CTX_ctrl(ctx, SSL_CTRL_SET_TLSEXT_SERVERNAME_ARG, default, argument).Value == 1
              && SSL_CTX_callback_ctrl(ctx, SSL_CTRL_SET_TLSEXT_SERVERNAME_CB, callback).Value == 1;
        if (!installed)
        {
            throw new InvalidOperationException("Failed to install the SNI hostname matcher.");
        }

        ctx.State.SniHostnameMatcher = matcher;
    }

    private static int MatchServerName(IntPtr ssl, IntPtr alert, IntPtr argument)
    {
        const int SSL_TLSEXT_ERR_OK = 0;
        const int SSL_TLSEXT_ERR_ALERT_FATAL = 2;
        try
        {
            var state = (ContextState)GCHandle.FromIntPtr(argument).Target;
            var connection = state.Engines.Get(ssl);
            if (connection == null)
            {
                return SSL_TLSEXT_ERR_ALERT_FATAL;
            }

            string hostname = SSL.GetSniHostname(connection);
            return hostname == null || state.SniHostnameMatcher == null || state.SniHostnameMatcher(connection, hostname)
                ? SSL_TLSEXT_ERR_OK : SSL_TLSEXT_ERR_ALERT_FATAL;
        }
        catch (Exception)
        {
            return SSL_TLSEXT_ERR_ALERT_FATAL;
        }
    }

    private const int SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB = 63;
    private const int SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB_ARG = 64;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OcspCallback(IntPtr ssl, IntPtr argument);

    // As in tcnative, pass the response to the application. OpenSSL expects 1 for clients and 0 for servers.
    private static readonly OcspCallback OcspStatus = static (_, argument) => argument.ToInt32();

    internal static void EnableOcsp(SSLContext ctx, bool client)
    {
        if (SSL_CTX_ctrl(ctx, SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB_ARG, default, new IntPtr(client ? 1 : 0)).Value <= 0)
        {
            throw new InvalidOperationException("SSL_CTX_set_tlsext_status_arg() failed");
        }

        if (SSL_CTX_callback_ctrl(ctx, SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB,
                Marshal.GetFunctionPointerForDelegate(OcspStatus)).Value <= 0)
        {
            throw new InvalidOperationException("SSL_CTX_set_tlsext_status_cb() failed");
        }
    }

    internal static void DisableOcsp(SSLContext ctx)
    {
        SSL_CTX_callback_ctrl(ctx, SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB, IntPtr.Zero);
        SSL_CTX_ctrl(ctx, SSL_CTRL_SET_TLSEXT_STATUS_REQ_CB_ARG, default, IntPtr.Zero);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CompressCertificate(IntPtr ssl, IntPtr output, IntPtr input, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DecompressCertificate(IntPtr ssl, out IntPtr output, nuint expected, IntPtr input, nuint length);

    internal static int AddCertificateCompressionAlgorithm(SSLContext ctx, int direction, ICertificateCompressionAlgo algorithm)
    {
        return AddCertificateCompressionAlgorithm0(ctx, direction, algorithm.AlgorithmId(), algorithm);
    }

    private static int AddCertificateCompressionAlgorithm0(SSLContext ctx, int direction, int algorithmId,
        ICertificateCompressionAlgo algorithm)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(algorithm);
        if ((direction & SSL_CERT_COMPRESSION_DIRECTION_BOTH) == 0)
        {
            throw new ArgumentException("Invalid direction specified", nameof(direction));
        }

        if (!LibCrypto.BoringSsl || SSL_CTX_add_cert_compression_alg == null ||
            CBB_add_bytes == null || CRYPTO_BUFFER_new == null)
        {
            throw new NotSupportedException("TLS Cert Compression only supported by BoringSSL");
        }

        if (algorithmId is not (ICertificateCompressionAlgo.TLS_EXT_CERT_COMPRESSION_ZLIB or
            ICertificateCompressionAlgo.TLS_EXT_CERT_COMPRESSION_BROTLI or
            ICertificateCompressionAlgo.TLS_EXT_CERT_COMPRESSION_ZSTD))
        {
            throw new ArgumentException("Unrecognized certificate compression algorithm", nameof(algorithmId));
        }

        int Compress(IntPtr ssl, IntPtr output, IntPtr input, nuint length)
        {
            try
            {
                byte[] bytes = new byte[checked((int)length)];
                Marshal.Copy(input, bytes, 0, bytes.Length);
                byte[] result = algorithm.Compress(ssl, bytes);
                return result == null ? 0 : CBB_add_bytes(output, result, (nuint)result.Length);
            }
            catch (Exception)
            {
                // cert_compress.c clears callback exceptions and reports failure to BoringSSL.
                return 0;
            }
        }

        int Decompress(IntPtr ssl, out IntPtr output, nuint expected, IntPtr input, nuint length)
        {
            output = IntPtr.Zero;
            try
            {
                byte[] bytes = new byte[checked((int)length)];
                Marshal.Copy(input, bytes, 0, bytes.Length);
                byte[] result = algorithm.Decompress(ssl, checked((int)expected), bytes);
                if (result == null || (nuint)result.Length != expected)
                {
                    return 0;
                }

                // CRYPTO_BUFFER_new copies the result. BoringSSL owns the returned buffer.
                output = CRYPTO_BUFFER_new(result, expected, IntPtr.Zero);
                return output == IntPtr.Zero ? 0 : 1;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        CompressCertificate compress = (direction & SSL_CERT_COMPRESSION_DIRECTION_COMPRESS) != 0 ? Compress : null;
        DecompressCertificate decompress = (direction & SSL_CERT_COMPRESSION_DIRECTION_DECOMPRESS) != 0 ? Decompress : null;
        int result = SSL_CTX_add_cert_compression_alg(ctx, (ushort)algorithmId,
            compress == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(compress),
            decompress == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(decompress));
        if (result == 0)
        {
            throw new InvalidOperationException("Failed trying to add certificate compression algorithm");
        }

        var callbacks = ctx.State.CompressionCallbacks ??= new List<Delegate>();
        if (compress != null)
        {
            callbacks.Add(compress);
        }

        if (decompress != null)
        {
            callbacks.Add(decompress);
        }

        return result;
    }

    internal static void AddCredential(SSLContext ctx, SSLCredential credential)
    {
        if (SSL_CTX_add1_credential == null)
        {
            throw new NotSupportedException("SSL_CREDENTIAL API not available.");
        }

        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(credential);
        if (SSL_CTX_add1_credential(ctx, credential) == 0)
        {
            throw new InvalidOperationException("Failed to add credential to SSL_CTX");
        }
    }

    internal static void SetMaxCertList(SSLContext ctx, int size)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (LibCrypto.BoringSsl)
        {
            SSL_CTX_set_max_cert_list(ctx, unchecked((nuint)size));
            return;
        }

        const int SSL_CTRL_SET_MAX_CERT_LIST = 51;
        Control(ctx, SSL_CTRL_SET_MAX_CERT_LIST, size);
    }

    internal static bool SupportsPrivateKeyMethod()
    {
        return SSL_CTX_set_private_key_method != null;
    }

    internal static void SetPrivateKeyMethod(SSLContext ctx, IAsyncSSLPrivateKeyMethod method)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(method);
        SetPrivateKeyMethod0(ctx, method);
    }

    private static void SetPrivateKeyMethod0(SSLContext ctx, IAsyncSSLPrivateKeyMethod method)
    {
        if (!SupportsPrivateKeyMethod())
        {
            throw new NotSupportedException("Private key methods require BoringSSL or AWS-LC.");
        }

        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            Volatile.Write(ref ctx.State.PrivateKeyMethod, method);
            SSL_CTX_set_private_key_method(ctx, method == null ? IntPtr.Zero : SSLPrivateKeyMethod.Address);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    internal static void SetUseTasks(SSLContext ctx, bool useTasks)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            Volatile.Write(ref ctx.State.UseTasks, useTasks);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    internal static void SetCertificateCallback(SSLContext ctx, ICertificateCallback callback)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            IntPtr pointer = callback == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(SelectCertificate);
            Volatile.Write(ref ctx.State.CertificateCallback, callback);
            SSL_CTX_set_cert_cb(ctx, pointer, IntPtr.Zero);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    private static int CertificateCb(IntPtr ssl, IntPtr argument)
    {
        SslState state = null;
        try
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return 0;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            if (state.Task != null)
            {
                if (!state.Task.Complete)
                {
                    return -1;
                }

                int result = state.Task.ReturnValue;
                state.Task = null;
                return result;
            }

            ICertificateCallback callback = Volatile.Read(ref state.Context.CertificateCallback);
            Connection connection = state.Context.Engines.Get(ssl);
            if (callback == null || connection == null)
            {
                return 0;
            }

            byte[] types = null;
            byte[][] issuers = null;
            if (state.Context.Mode != SSL_MODE_SERVER)
            {
                types = KeyTypes(ssl);
                issuers = PrincipalBytes(SSL_get_client_CA_list(ssl));
            }

            if (Volatile.Read(ref state.Context.UseTasks))
            {
                state.TaskConsumed = false;
                state.Task = new CertificateCallbackTask(connection, types, issuers, callback);
                return -1;
            }

            callback.Handle(connection, types, issuers);
            return 1;
        }
        catch (Exception cause)
        {
            if (state != null)
            {
                state.CallbackFailure = cause;
            }

            return 0;
        }
    }

    [Obsolete("Use SetCertificateCallback instead.")]
    internal static void SetCertRequestedCallback(SSLContext ctx, ICertificateRequestedCallback callback)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            IntPtr pointer = callback == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(RequestCertificate);
            Volatile.Write(ref ctx.State.CertRequestedCallback, callback);
            SSL_CTX_set_client_cert_cb(ctx, pointer);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    private static int CertRequested(IntPtr ssl, ref IntPtr certOut, ref IntPtr keyOut)
    {
        SslState state = null;
        try
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return -1;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            ICertificateRequestedCallback callback = Volatile.Read(ref state.Context.CertRequestedCallback);
            Connection connection = state.Context.Engines.Get(ssl);
            if (callback == null || connection == null)
            {
                return -1;
            }

            callback.Requested(connection, ref certOut, ref keyOut, KeyTypes(ssl),
                PrincipalBytes(SSL_get_client_CA_list(ssl)));
            return certOut == IntPtr.Zero ? 0 : 1;
        }
        catch (Exception cause)
        {
            if (state != null)
            {
                state.CallbackFailure = cause;
            }

            return -1;
        }
    }

    private static byte[] KeyTypes(IntPtr ssl)
    {
        const int SSL_CTRL_GET_CLIENT_CERT_TYPES = 103;
        int count = (int)GetCertificateTypes(ssl, SSL_CTRL_GET_CLIENT_CERT_TYPES, default, out IntPtr pointer).Value;
        if (count <= 0)
        {
            return null;
        }

        byte[] types = new byte[count];
        Marshal.Copy(pointer, types, 0, count);
        return types;
    }

    private static byte[][] PrincipalBytes(IntPtr names)
    {
        if (names == IntPtr.Zero)
        {
            return null;
        }

        int count = LibCrypto.Functions.UntrustedCount(names);
        if (count <= 0)
        {
            return null;
        }

        byte[][] principals = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            IntPtr name = LibCrypto.Functions.UntrustedValue(names, i);
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int length = LibCrypto.Functions.i2d_X509_NAME(name, ref buffer);
                if (length < 0)
                {
                    return Array.Empty<byte[]>();
                }

                principals[i] = new byte[length];
                Marshal.Copy(buffer, principals[i], 0, length);
            }
            finally
            {
                LibCrypto.Functions.CRYPTO_free(buffer, IntPtr.Zero, 0);
            }
        }

        return principals;
    }

    internal static void SetCertVerifyCallback(SSLContext ctx, CertificateVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            IntPtr callback = verifier == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(VerifyCertificate);
            Volatile.Write(ref ctx.State.Verifier, verifier);
            if (LibCrypto.BoringSsl)
            {
                int mode = SetVerifyConfig(ref ctx.State.VerifyMode, ref ctx.State.VerifyDepth, SSL_CVERIFY_IGNORED, -1);
                SSL_CTX_set_custom_verify(ctx, verifier == null ? 0 : mode,
                    verifier == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(CustomVerify));
            }
            else
            {
                SSL_CTX_set_cert_verify_callback(ctx, callback, IntPtr.Zero);
            }
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    private static int SslCertCustomVerify(IntPtr ssl, IntPtr alert)
    {
        const int VerifyOk = 0;
        const int VerifyInvalid = 1;
        const int VerifyRetry = 2;
        SslState state = null;
        int result = X509_V_ERR_UNSPECIFIED;
        try
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return VerifyInvalid;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            if (state.Task is CertificateVerifierTask task)
            {
                if (!task.Complete)
                {
                    return VerifyRetry;
                }

                result = task.ReturnValue;
                state.Task = null;
            }
            else
            {
                IntPtr chain = SSL_get0_peer_certificates(ssl);
                var verifier = Volatile.Read(ref state.Context.Verifier);
                if (chain == IntPtr.Zero || verifier == null)
                {
                    return VerifyInvalid;
                }

                int count = LibCrypto.Functions.UntrustedCount(chain);
                var certs = new byte[Math.Min(state.VerifyDepth, count)][];
                for (int i = 0; i < certs.Length; i++)
                {
                    IntPtr buffer = LibCrypto.Functions.UntrustedValue(chain, i);
                    certs[i] = new byte[checked((int)CRYPTO_BUFFER_len(buffer))];
                    Marshal.Copy(CRYPTO_BUFFER_data(buffer), certs[i], 0, certs[i].Length);
                }

                string auth = AuthenticationMethod(ssl);
                if (Volatile.Read(ref state.Context.UseTasks))
                {
                    state.TaskConsumed = false;
                    state.Task = new CertificateVerifierTask(state.Context.Engines.Get(ssl), certs, auth, verifier, count);
                    return VerifyRetry;
                }

                result = CertificateVerifierTask.Verify(ssl, certs, auth, verifier, count);
            }
        }
        catch (Exception cause)
        {
            if (state != null)
            {
                state.CallbackFailure = cause;
            }
        }

        if (result == X509_V_OK)
        {
            return VerifyOk;
        }

        Marshal.WriteByte(alert, (byte)SSL_alert_from_verify_result(new CLong(result)));
        return VerifyInvalid;
    }

    private static int SslCertVerify(IntPtr store, IntPtr argument)
    {
        int result = X509_V_ERR_UNSPECIFIED;
        SslState state = null;
        try
        {
            IntPtr ssl = LibCrypto.Functions.X509_STORE_CTX_get_ex_data(store, SSL_get_ex_data_X509_STORE_CTX_idx());
            if (ssl == IntPtr.Zero)
            {
                return 0;
            }

            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return 0;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            CertificateVerifier verifier = Volatile.Read(ref state.Context.Verifier);
            if (verifier == null)
            {
                return 0;
            }

            IntPtr chain = LibCrypto.Functions.X509_STORE_CTX_get0_untrusted(store);
            if (chain == IntPtr.Zero)
            {
                return 0;
            }

            int count = LibCrypto.Functions.UntrustedCount(chain);
            byte[][] certs = GetCerts(chain, Math.Min(state.VerifyDepth, count));
            if (certs == null)
            {
                return 0;
            }

            result = verifier.Verify(ssl, certs, AuthenticationMethod(ssl));
            if ((result == X509_V_ERR_UNSPECIFIED || result == X509_V_ERR_CERT_UNTRUSTED) && certs.Length < count)
            {
                result = X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY;
            }

            return result == X509_V_OK ? 1 : 0;
        }
        catch (Exception cause)
        {
            // Propagate the pending exception after returning across the native callback boundary.
            result = X509_V_ERR_UNSPECIFIED;
            if (state != null)
            {
                state.CallbackFailure = cause;
            }

            return 0;
        }
        finally
        {
            LibCrypto.Functions.X509_STORE_CTX_set_error(store, result);
        }
    }

    internal static byte[][] GetCerts(IntPtr chain, int length)
    {
        byte[][] certs = new byte[length][];
        for (int i = 0; i < length; i++)
        {
            IntPtr cert = LibCrypto.Functions.UntrustedValue(chain, i);
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int size = LibCrypto.Functions.i2d_X509(cert, ref buffer);
                if (size <= 0)
                {
                    return null;
                }

                certs[i] = new byte[size];
                Marshal.Copy(buffer, certs[i], 0, size);
            }
            finally
            {
                LibCrypto.Functions.CRYPTO_free(buffer, IntPtr.Zero, 0);
            }
        }

        return certs;
    }

    private static string AuthenticationMethod(IntPtr ssl)
    {
        IntPtr cipher = SSL_get_current_cipher(ssl);
        if (cipher == IntPtr.Zero)
        {
            return "UNKNOWN";
        }

        return CipherAuthenticationMethod(cipher);
    }

    internal static string CipherAuthenticationMethod(IntPtr cipher)
    {
        if (LibCrypto.BoringSsl)
        {
            return SSL_CIPHER_get_kx_nid(cipher) switch
            {
                951 => "RSA",
                952 when SSL_CIPHER_get_auth_nid(cipher) == 954 => "ECDHE_RSA",
                952 when SSL_CIPHER_get_auth_nid(cipher) == 955 => "ECDHE_ECDSA",
                957 => "ECDHE_RSA",
                _ => "UNKNOWN"
            };
        }

        const int NID_kx_rsa = 1037;
        const int NID_kx_ecdhe = 1038;
        const int NID_kx_dhe = 1039;
        const int NID_kx_any = 1063;
        const int NID_auth_rsa = 1046;
        const int NID_auth_ecdsa = 1047;
        const int NID_auth_dss = 1049;
        const int NID_auth_null = 1053;

        return SSL_CIPHER_get_kx_nid(cipher) switch
        {
            NID_kx_rsa => "RSA",
            NID_kx_dhe => SSL_CIPHER_get_auth_nid(cipher) switch
            {
                NID_auth_dss => "DHE_DSS",
                NID_auth_rsa => "DHE_RSA",
                NID_auth_null => "DH_anon",
                _ => "UNKNOWN"
            },
            NID_kx_ecdhe => SSL_CIPHER_get_auth_nid(cipher) switch
            {
                NID_auth_ecdsa => "ECDHE_ECDSA",
                NID_auth_rsa => "ECDHE_RSA",
                NID_auth_null => "ECDH_anon",
                _ => "UNKNOWN"
            },
            NID_kx_any => "ECDHE_RSA",
            _ => "UNKNOWN"
        };
    }

    internal static bool SetCurvesList(SSLContext ctx, params string[] curves)
    {
        ArgumentNullException.ThrowIfNull(curves);
        if (curves.Length == 0)
        {
            throw new ArgumentException("At least one group is required.", nameof(curves));
        }

        return SetCurvesList0(ctx, string.Join(":", curves));
    }

    private static bool SetCurvesList0(SSLContext ctx, string curves)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        const int SSL_CTRL_SET_GROUPS_LIST = 92;
        IntPtr names = Marshal.StringToCoTaskMemUTF8(curves);
        try
        {
            return SSL_CTX_ctrl(ctx, SSL_CTRL_SET_GROUPS_LIST, default, names).Value == 1;
        }
        finally
        {
            Marshal.FreeCoTaskMem(names);
        }
    }

    internal static bool SetCipherSuite(SSLContext ctx, string ciphers, bool tlsv13)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (string.IsNullOrEmpty(ciphers))
        {
            return false;
        }

        // BoringSSL always enables its fixed set of TLS 1.3 cipher suites.
        if (tlsv13 && LibCrypto.BoringSsl)
        {
            return true;
        }

        int result = tlsv13 ? SSL_CTX_set_ciphersuites(ctx, ciphers) : SSL_CTX_set_cipher_list(ctx, ciphers);
        if (result == 0)
        {
            throw new InvalidOperationException("Unable to configure permitted SSL ciphers (" + GetLastError() + ")");
        }

        return true;
    }

    internal static void SetOptions(SSLContext ctx, int opt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        SSL_CTX_set_options(ctx, unchecked((uint)opt));
    }

    internal static int GetOptions(SSLContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return unchecked((int)SSL_CTX_get_options(ctx));
    }

    internal static int SetMode(SSLContext ctx, int mode)
    {
        return (int)Control(ctx, SSL_CTRL_MODE, mode);
    }

    internal static int GetMode(SSLContext ctx)
    {
        return (int)Control(ctx, SSL_CTRL_MODE, 0);
    }

    internal static long GetSessionCacheSize(SSLContext ctx)
    {
        return Control(ctx, SSL_CTRL_GET_SESS_CACHE_SIZE, 0);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NewSessionCallback(IntPtr ssl, IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetSessionCallback(IntPtr ssl, IntPtr id, int length, out int copy);

    private static readonly NewSessionCallback NewSession = NewSessionCb;
    private static readonly GetSessionCallback GetSession = GetSessionCb;

    internal static void SetSSLSessionCache(SSLContext ctx, ISSLSessionCache cache)
    {
        ctx.State.SessionCache = cache;
        SSL_CTX_sess_set_new_cb(ctx, cache == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(NewSession));
        SSL_CTX_sess_set_get_cb(ctx, cache == null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(GetSession));
    }

    private static int NewSessionCb(IntPtr ssl, IntPtr session)
    {
        SslState state = null;
        try
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return 0;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            return state.Context.SessionCache?.SessionCreated(ssl, session) == true ? 1 : 0;
        }
        catch (Exception cause)
        {
            if (state != null)
            {
                state.CallbackFailure = cause;
            }

            return 0;
        }
    }

    private static IntPtr GetSessionCb(IntPtr ssl, IntPtr id, int length, out int copy)
    {
        // The cache takes the extra reference under its lock.
        copy = 0;
        SslState state = null;
        try
        {
            IntPtr data = SSL_get_ex_data(ssl, AppData.SslIndex);
            if (data == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            state = (SslState)GCHandle.FromIntPtr(data).Target;
            byte[] bytes = new byte[length];
            Marshal.Copy(id, bytes, 0, length);
            return state.Context.SessionCache?.GetSession(ssl, bytes) ?? IntPtr.Zero;
        }
        catch (Exception cause)
        {
            if (state != null)
            {
                state.CallbackFailure = cause;
            }

            return IntPtr.Zero;
        }
    }

    internal static bool SetSessionIdContext(SSLContext ctx, byte[] sidCtx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sidCtx);
        return SSL_CTX_set_session_id_context(ctx, sidCtx, (uint)sidCtx.Length) == 1;
    }

    internal static long SetSessionCacheMode(SSLContext ctx, int mode)
    {
        return Control(ctx, SSL_CTRL_SET_SESS_CACHE_MODE, mode);
    }

    internal static long SetSessionCacheTimeout(SSLContext ctx, int seconds)
    {
        return SSL_CTX_set_timeout(ctx, new CLong(seconds)).Value;
    }

    internal static void ClearOptions(SSLContext ctx, int options)
    {
        SSL_CTX_clear_options(ctx, unchecked((uint)options));
    }

    internal static long GetSessionCacheMode(SSLContext ctx)
    {
        return Control(ctx, SSL_CTRL_GET_SESS_CACHE_MODE, 0);
    }

    internal static long GetSessionCacheTimeout(SSLContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return SSL_CTX_get_timeout(ctx).Value;
    }

    internal static IntPtr GetSslCtx(SSLContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ObjectDisposedException.ThrowIf(ctx.IsClosed, ctx);
        return ctx.DangerousGetHandle();
    }
}
