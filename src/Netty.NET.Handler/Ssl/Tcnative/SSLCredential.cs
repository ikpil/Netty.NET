/*
 * Copyright 2025 The Netty Project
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

using System;
using System.Runtime.InteropServices;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal sealed class SSLCredential : SafeHandle
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetKey(SSLCredential credential, SSL.PrivateKey key);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetChain(SSLCredential credential, IntPtr[] buffers, nuint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetId(SSLCredential credential, byte[] id, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetIssuer(SSLCredential credential, int match);

    private static class Functions
    {
        internal static readonly LibSsl.Method New = LibSsl.Bind<LibSsl.Method>("SSL_CREDENTIAL_new_x509");
        internal static readonly LibCrypto.Release Free = LibSsl.Bind<LibCrypto.Release>("SSL_CREDENTIAL_free");
        internal static readonly LibCrypto.Release FreeBuffer = LibSsl.Bind<LibCrypto.Release>("CRYPTO_BUFFER_free");
        internal static readonly SetKey PrivateKey = LibSsl.Bind<SetKey>("SSL_CREDENTIAL_set1_private_key");
        internal static readonly SetChain Chain = LibSsl.Bind<SetChain>("SSL_CREDENTIAL_set1_cert_chain");
        internal static readonly SetId TrustAnchor = LibSsl.Bind<SetId>("SSL_CREDENTIAL_set1_trust_anchor_id");
        internal static readonly SetIssuer Issuer = LibSsl.Bind<SetIssuer>("SSL_CREDENTIAL_set_must_match_issuer");
    }

    private SSLCredential() : base(IntPtr.Zero, true)
    {
        SetHandle(Functions.New());
        if (IsInvalid)
        {
            throw new InvalidOperationException("SSL_CREDENTIAL_new_x509 failed: " + SSL.GetLastError());
        }
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        Functions.Free(handle);
        return true;
    }

    internal static SSLCredential NewX509()
    {
        if (!LibCrypto.BoringSsl)
        {
            throw new NotSupportedException("SSL_CREDENTIAL API not available.");
        }

        return new SSLCredential();
    }

    internal static void Free(SSLCredential credential)
    {
        credential?.Dispose();
    }

    internal static void SetPrivateKey(SSLCredential credential, SSL.PrivateKey key)
    {
        if (Functions.PrivateKey(credential, key) == 0)
        {
            throw new InvalidOperationException("Failed to set private key: " + SSL.GetLastError());
        }
    }

    internal static void SetCertChain(SSLCredential credential, SSL.X509Chain chain)
    {
        int count = LibCrypto.Functions.OPENSSL_sk_num(chain);
        if (count == 0)
        {
            throw new InvalidOperationException("Certificate chain stack is empty");
        }

        // The CLR chain holds X509 pointers. BoringSSL credentials retain CRYPTO_BUFFERs.
        byte[][] certs = SSLContext.GetCerts(chain.DangerousGetHandle(), count);
        GC.KeepAlive(chain);
        if (certs == null)
        {
            throw new InvalidOperationException("Failed to encode certificate chain: " + SSL.GetLastError());
        }

        var buffers = new IntPtr[count];
        try
        {
            for (int i = 0; i < count; i++)
            {
                buffers[i] = LibSsl.Functions.CRYPTO_BUFFER_new(certs[i], (nuint)certs[i].Length, IntPtr.Zero);
                if (buffers[i] == IntPtr.Zero)
                {
                    throw new OutOfMemoryException("Unable to allocate certificate buffer");
                }
            }

            if (Functions.Chain(credential, buffers, (nuint)count) == 0)
            {
                throw new InvalidOperationException("Failed to set certificate chain: " + SSL.GetLastError());
            }
        }
        finally
        {
            foreach (IntPtr buffer in buffers)
            {
                if (buffer != IntPtr.Zero)
                {
                    Functions.FreeBuffer(buffer);
                }
            }
        }
    }

    internal static void SetTrustAnchorId(SSLCredential credential, byte[] id)
    {
        if (id.Length != 0 && Functions.TrustAnchor(credential, id, (nuint)id.Length) == 0)
        {
            throw new InvalidOperationException("Failed to set trust anchor ID: " + SSL.GetLastError());
        }
    }

    internal static void SetMustMatchIssuer(SSLCredential credential, bool match)
    {
        Functions.Issuer(credential, match ? 1 : 0);
    }
}
