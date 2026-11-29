/*
 * Copyright 2014 The Netty Project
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
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Ssl.Util;

// The base certificate must be initialized in the constructor, so parsing errors surface during construction.
public sealed class LazyX509Certificate : X509Certificate2
{

    private readonly byte[] bytes;
    private readonly X509Certificate2 wrapped;

    /**
     * Creates a new instance which will lazy parse the given bytes. Be aware that the bytes will not be cloned.
     */
    public LazyX509Certificate(byte[] bytes) : this(ObjectUtil.CheckNotNull(bytes, "bytes"), Unwrap(bytes))
    {
    }

    private LazyX509Certificate(byte[] bytes, X509Certificate2 wrapped) : base(wrapped)
    {
        this.bytes = bytes;
        this.wrapped = wrapped;
    }

    public byte[] GetEncoded()
    {
        return (byte[]) bytes.Clone();
    }

    private static X509Certificate2 Unwrap(byte[] bytes)
    {
        try
        {
            return X509CertificateLoader.LoadCertificate(bytes);
        }
        catch (CryptographicException e)
        {
            throw new InvalidOperationException(ThrowableUtil.ThrowableToString(e), e);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            wrapped.Dispose();
        }

        base.Dispose(disposing);
    }
}
