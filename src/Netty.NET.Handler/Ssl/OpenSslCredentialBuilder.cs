/*
 * Copyright 2026 The Netty Project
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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

/// <summary>Builds a BoringSSL X.509 credential from a private key and a leaf-first certificate chain.</summary>
public sealed class OpenSslCredentialBuilder
{
    private readonly AsymmetricAlgorithm _privateKey;
    private readonly X509Certificate2[] _certificateChain;
    private byte[] _trustAnchorId;
    private bool _mustMatchIssuer;

    private OpenSslCredentialBuilder(AsymmetricAlgorithm privateKey, X509Certificate2[] certificateChain)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentNullException.ThrowIfNull(certificateChain);
        _privateKey = privateKey;
        _certificateChain = (X509Certificate2[])certificateChain.Clone();
        ObjectUtil.CheckNonEmpty(_certificateChain, nameof(certificateChain));
    }

    public static OpenSslCredentialBuilder ForX509(AsymmetricAlgorithm privateKey, params X509Certificate2[] certificateChain)
    {
        return new OpenSslCredentialBuilder(privateKey, certificateChain);
    }

    /// <summary>Set the ASN.1 DER-encoded trust anchor identifier.</summary>
    public OpenSslCredentialBuilder TrustAnchorId(byte[] trustAnchorId)
    {
        ArgumentNullException.ThrowIfNull(trustAnchorId);
        _trustAnchorId = (byte[])trustAnchorId.Clone();
        return this;
    }

    public OpenSslCredentialBuilder MustMatchIssuer(bool mustMatchIssuer)
    {
        _mustMatchIssuer = mustMatchIssuer;
        return this;
    }

    /// <summary>The caller owns the returned reference and must release it.</summary>
    public IOpenSslCredential Build()
    {
        OpenSsl.EnsureAvailability();
        if (!IOpenSslCredential.IsAvailable())
        {
            throw new NotSupportedException("SSL_CREDENTIAL API is not supported");
        }

        SSLCredential credential = null;
        SSL.X509Chain chain = null;
        SSL.PrivateKey key = null;
        try
        {
            credential = CreateCredential();
            key = GetPrivateKeyPointer();
            SSLCredential.SetPrivateKey(credential, key);
            chain = CreateCertChainPointer();
            SSLCredential.SetCertChain(credential, chain);

            if (_trustAnchorId != null)
            {
                SSLCredential.SetTrustAnchorId(credential, _trustAnchorId);
            }

            if (_mustMatchIssuer)
            {
                SSLCredential.SetMustMatchIssuer(credential, true);
            }

            var result = new DefaultOpenSslCredential(credential, IOpenSslCredential.CredentialType.X509);
            credential = null;
            return result;
        }
        catch (Exception cause)
        {
            throw new InvalidOperationException("Failed to build SSL credential", cause);
        }
        finally
        {
            SSLCredential.Free(credential);
            SSL.FreeX509Chain(chain);
            SSL.FreePrivateKey(key);
        }
    }

    private static SSLCredential CreateCredential()
    {
        return SSLCredential.NewX509();
    }

    private SSL.PrivateKey GetPrivateKeyPointer()
    {
        IntPtr bio = ReferenceCountedOpenSslContext.ToBIO(UnpooledByteBufAllocator.Default, _privateKey);
        try
        {
            return SSL.ParsePrivateKey(bio, null);
        }
        finally
        {
            SSL.FreeBIO(bio);
        }
    }

    private SSL.X509Chain CreateCertChainPointer()
    {
        try
        {
            IntPtr bio = ReferenceCountedOpenSslContext.ToBIO(UnpooledByteBufAllocator.Default, _certificateChain);
            try
            {
                return SSL.ParseX509Chain(bio);
            }
            finally
            {
                SSL.FreeBIO(bio);
            }
        }
        catch (Exception cause)
        {
            throw new InvalidOperationException("Failed to encode certificate chain", cause);
        }
    }
}
