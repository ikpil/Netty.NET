/*
 * Copyright 2015 The Netty Project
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

// X509Certificate.getInstance and its javax CertificateException have no counterpart: a CryptographicException of the
// loader becomes the InvalidOperationException of unwrap() (IllegalStateException). getEncoded() returns a copy of
// the bytes.
public sealed class LazyJavaxX509Certificate : X509Certificate
{
    private readonly byte[] bytes;
    private readonly X509Certificate2 wrapped;

    /**
     * Creates a new instance which will lazy parse the given bytes. Be aware that the bytes will not be cloned.
     */
    public LazyJavaxX509Certificate(byte[] bytes) : this(ObjectUtil.CheckNotNull(bytes, "bytes"), Unwrap(bytes))
    {
    }

    private LazyJavaxX509Certificate(byte[] bytes, X509Certificate2 wrapped) : base(wrapped)
    {
        this.bytes = bytes;
        this.wrapped = wrapped;
    }

    public byte[] GetEncoded()
    {
        return (byte[]) bytes.Clone();
    }

    /**
     * Return the underyling {@code byte[]} without cloning it first. This {@code byte[]} <strong>must</strong> never
     * be mutated.
     */
    internal byte[] GetBytes()
    {
        return bytes;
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
