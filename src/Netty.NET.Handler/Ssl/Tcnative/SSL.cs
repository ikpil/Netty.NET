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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class SSL
{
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

    internal const int SSL_CVERIFY_NONE = 0;
    internal const int SSL_MODE_CLIENT = 0;
    internal const int SSL_MODE_SERVER = 1;
    internal const int SSL_MODE_COMBINED = 2;

    internal const int SSL_OP_LEGACY_SERVER_CONNECT = 1 << 2;
    internal const int SSL_OP_NO_SESSION_RESUMPTION_ON_RENEGOTIATION = 1 << 16;
    internal const int SSL_OP_NO_COMPRESSION = 1 << 17;
    internal const int SSL_OP_ALLOW_UNSAFE_LEGACY_RENEGOTIATION = 1 << 18;
    internal const int SSL_OP_NO_SSLV3 = 1 << 25;
    internal const int SSL_OP_NO_TLSV1 = 1 << 26;
    internal const int SSL_OP_NO_TLSV1_2 = 1 << 27;
    internal const int SSL_OP_NO_TLSV1_1 = 1 << 28;
    internal const int SSL_MODE_AUTO_RETRY = 4;
    internal const int SSL_MODE_RELEASE_BUFFERS = 16;
    internal const int SSL_SESS_CACHE_OFF = 0;

    private const int ERR_LEN = 256;
    private const int OPENSSL_VERSION = 0;

    internal static int Version()
    {
        return unchecked((int)LibCrypto.Functions.OpenSSL_version_num().Value);
    }

    internal static string VersionString()
    {
        return Marshal.PtrToStringUTF8(LibCrypto.Functions.OpenSSL_version(OPENSSL_VERSION));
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
