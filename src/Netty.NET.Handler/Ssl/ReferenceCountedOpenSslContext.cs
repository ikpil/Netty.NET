/*
 * Copyright 2016 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal abstract class ReferenceCountedOpenSslContext : SslContext
{
    internal static void SetVerifyCallback(SSLContext ctx, IX509TrustManager manager)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(manager);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            SetVerifyCallback(ctx, ctx.State.Engines, manager);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    private static void SetVerifyCallback(SSLContext ctx, OpenSslEngineMap engines, IX509TrustManager manager)
    {
        bool server = ctx.State.Mode == SSL.SSL_MODE_SERVER;
        SSLContext.SetCertVerifyCallback(ctx, manager is IX509ExtendedTrustManager extended
            ? new ExtendedTrustManagerVerifyCallback(engines, extended, server)
            : new TrustManagerVerifyCallback(engines, manager, server));

        if (!server)
        {
            return;
        }

        X509Certificate2[] issuers = manager.GetAcceptedIssuers();
        if (issuers == null || issuers.Length == 0)
        {
            return;
        }

        IntPtr bio = ToBIO(UnpooledByteBufAllocator.Default, issuers);
        try
        {
            if (!SSLContext.SetCACertificateBio(ctx, bio))
            {
                string message = "unable to setup accepted issuers for trustmanager " + manager;
                int error = SSL.GetLastErrorNumber();
                if (error != 0)
                {
                    message += ". " + SSL.GetErrorString(unchecked((uint)error));
                }

                throw new AuthenticationException(message);
            }
        }
        finally
        {
            FreeBio(bio);
        }
    }

    internal static void SetCertificateCallback(SSLContext ctx, OpenSslKeyMaterialProvider provider, bool hasTmpDhKeys)
    {
        var manager = new OpenSslKeyMaterialManager(provider, hasTmpDhKeys);
        SSLContext.SetCertificateCallback(ctx, ctx.State.Mode == SSL.SSL_MODE_SERVER
            ? new OpenSslServerCertificateCallback(manager)
            : new OpenSslClientCertificateCallback(manager));
    }

    internal static void FreeBio(IntPtr bio)
    {
        if (bio != IntPtr.Zero)
        {
            SSL.FreeBIO(bio);
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, object key)
    {
        if (key == null)
        {
            return IntPtr.Zero;
        }

        IPemEncoded pem = PemPrivateKey.ToPEM(allocator, true, key);
        try
        {
            return ToBIO(allocator, (IPemEncoded)pem.Retain());
        }
        finally
        {
            pem.Release();
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, params object[] certChain)
    {
        if (certChain == null)
        {
            return IntPtr.Zero;
        }

        ObjectUtil.CheckNonEmpty(certChain, "certChain");

        IPemEncoded pem = PemX509Certificate.ToPEM(allocator, true, certChain);
        try
        {
            return ToBIO(allocator, (IPemEncoded)pem.Retain());
        }
        finally
        {
            pem.Release();
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, IPemEncoded pem)
    {
        try
        {
            ByteBuf content = pem.Content();
            if (content.IsDirect())
            {
                return NewBIO(content.RetainedSlice());
            }

            ByteBuf buffer = allocator.DirectBuffer(content.ReadableBytes());
            try
            {
                buffer.WriteBytes(content, content.ReaderIndex(), content.ReadableBytes());
                return NewBIO(buffer.RetainedSlice());
            }
            finally
            {
                try
                {
                    if (pem.IsSensitive())
                    {
                        SslUtils.Zeroout(buffer);
                    }
                }
                finally
                {
                    buffer.Release();
                }
            }
        }
        finally
        {
            pem.Release();
        }
    }

    private static IntPtr NewBIO(ByteBuf buffer)
    {
        try
        {
            IntPtr bio = SSL.NewMemBIO();
            try
            {
                int readable = buffer.ReadableBytes();
                if (SSL.BioWrite(bio, buffer.AsReadOnlySpan(buffer.ReaderIndex(), readable), readable) != readable)
                {
                    throw new InvalidOperationException("Could not write data to memory BIO");
                }

                return bio;
            }
            catch
            {
                SSL.FreeBIO(bio);
                throw;
            }
        }
        finally
        {
            buffer.Release();
        }
    }
}
