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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.Handler.Ssl.Util;

namespace Netty.NET.Handler.Ssl;

internal abstract class AbstractCertificateVerifier : CertificateVerifier
{
    private readonly OpenSslEngineMap _engines;

    protected AbstractCertificateVerifier(OpenSslEngineMap engines)
    {
        _engines = engines;
    }

    public sealed override int Verify(IntPtr ssl, byte[][] chain, string auth)
    {
        SSL.Connection engine = _engines.Get(ssl);
        if (engine == null)
        {
            return X509_V_ERR_UNSPECIFIED;
        }

        var peerCerts = new X509Certificate2[chain.Length];
        try
        {
            for (int i = 0; i < chain.Length; i++)
            {
                peerCerts[i] = new LazyX509Certificate(chain[i]);
            }

            Verify(engine, peerCerts, auth);
            return X509_V_OK;
        }
        catch (Exception cause)
        {
            engine.InitHandshakeException(cause);
            return cause is OpenSslCertificateException error ? error.ErrorCode() : TranslateToError(cause);
        }
        finally
        {
            foreach (var cert in peerCerts)
            {
                cert?.Dispose();
            }
        }
    }

    private static int TranslateToError(Exception cause)
    {
        for (Exception current = cause; current != null; current = current.InnerException)
        {
            if (current is CertPathValidatorException path)
            {
                return path.Reason switch
                {
                    CertPathValidatorException.BasicReason.Expired => X509_V_ERR_CERT_HAS_EXPIRED,
                    CertPathValidatorException.BasicReason.NotYetValid => X509_V_ERR_CERT_NOT_YET_VALID,
                    CertPathValidatorException.BasicReason.Revoked => X509_V_ERR_CERT_REVOKED,
                    _ => X509_V_ERR_CERT_UNTRUSTED
                };
            }
        }

        return cause is CryptographicException ? X509_V_ERR_CERT_UNTRUSTED : X509_V_ERR_UNSPECIFIED;
    }

    protected abstract void Verify(SSL.Connection engine, X509Certificate2[] peerCerts, string auth);
}

internal sealed class CertPathValidatorException : CryptographicException
{
    internal enum BasicReason
    {
        Expired,
        NotYetValid,
        Revoked
    }

    internal BasicReason Reason { get; }

    internal CertPathValidatorException(BasicReason reason) : base(reason.ToString())
    {
        Reason = reason;
    }
}
