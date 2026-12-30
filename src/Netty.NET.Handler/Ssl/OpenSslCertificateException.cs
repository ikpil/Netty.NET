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
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// Carries an OpenSSL certificate verification error code. SslStream does not
/// use this code to select a TLS alert.
/// </summary>
public sealed class OpenSslCertificateException : CryptographicException
{
    private readonly int errorCode;

    public OpenSslCertificateException(int errorCode)
        : this((string) null, errorCode)
    {
    }

    public OpenSslCertificateException(string message, int errorCode)
        : this(message, null, errorCode)
    {
    }

    public OpenSslCertificateException(string message, Exception cause, int errorCode)
        : base(message, cause)
    {
        if (OpenSsl.IsAvailable() && !CertificateVerifier.IsValid(errorCode))
        {
            throw new ArgumentException($"errorCode '{errorCode}' invalid", nameof(errorCode));
        }

        this.errorCode = errorCode;
    }

    public OpenSslCertificateException(Exception cause, int errorCode)
        : this(null, cause, errorCode)
    {
    }

    public int ErrorCode()
    {
        return errorCode;
    }
}
