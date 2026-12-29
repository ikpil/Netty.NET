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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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

    private static readonly PasswordCallback Password = SslPasswordCallback;
    internal static readonly IntPtr PasswordCallbackAddress = Marshal.GetFunctionPointerForDelegate(Password);
    private static readonly InfoCallback Info = SslInfoCallback;

    internal sealed class ContextState
    {
        internal readonly int Protocol;
        internal readonly int Mode;
        internal readonly byte[] ContextId = new byte[20];
        internal readonly ReaderWriterLockSlim Mutex = new ReaderWriterLockSlim();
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
                SSL_CTX_set_options(ctx, SSL_OP_NO_SSLV3);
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

            SSL_CTX_set_options(ctx, SSL_OP_NO_COMPRESSION);
            SSL_CTX_set_options(ctx, SSL_OP_NO_SESSION_RESUMPTION_ON_RENEGOTIATION);
            SSL_CTX_clear_options(ctx, SSL_OP_ALLOW_UNSAFE_LEGACY_RENEGOTIATION | SSL_OP_LEGACY_SERVER_CONNECT);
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

    internal static int GetMode(SSLContext ctx)
    {
        return (int)Control(ctx, SSL_CTRL_MODE, 0);
    }

    internal static long GetSessionCacheSize(SSLContext ctx)
    {
        return Control(ctx, SSL_CTRL_GET_SESS_CACHE_SIZE, 0);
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
