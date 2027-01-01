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
using System.Formats.Asn1;
using System.Security.Cryptography;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslCredentialBuilderTest
{
    [Fact]
    public void TestBuildWithAllOptions()
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");
        var bundle = new CertificateBuilder().Subject("cn=rsa.localhost").SetIsCertificateAuthority(true).BuildSelfSigned();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        using var cert = bundle.GetCertificate();

        var oid = new AsnWriter(AsnEncodingRules.DER);
        oid.WriteObjectIdentifier("1.3.6.1.4.1.11129.9.10"); // Google's taiWE1
        byte[] trustAnchorId = oid.Encode();

        var credential = OpenSslCredentialBuilder.ForX509(key, cert)
            .TrustAnchorId(trustAnchorId)
            .MustMatchIssuer(true)
            .Build();

        Assert.NotNull(credential);
        credential.Release();
    }

    [Fact]
    public void CredentialLifetime()
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=rsa.localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        using var cert = bundle.GetCertificate();
        var credential = OpenSslCredentialBuilder.ForX509(key, cert).Build();
        var pointer = Assert.IsAssignableFrom<IOpenSslCredentialPointer>(credential);
        var handle = pointer.CredentialAddress();

        Assert.Equal(IOpenSslCredential.CredentialType.X509, credential.Type());
        Assert.Same(credential, credential.Retain().Touch());
        Assert.False(credential.Release());
        Assert.False(handle.IsClosed);
        Assert.True(credential.Release());
        Assert.True(handle.IsClosed);
        Assert.Throws<IllegalReferenceCountException>(() => pointer.CredentialAddress());
    }

    [Fact]
    public void RejectUnsupportedBackend()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable() && !OpenSsl.IsBoringSSL(), "Requires stock OpenSSL.");
        var bundle = new CertificateBuilder().Subject("cn=localhost").SetIsCertificateAuthority(true).BuildSelfSigned();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        using var cert = bundle.GetCertificate();
        Assert.Throws<NotSupportedException>(() => OpenSslCredentialBuilder.ForX509(key, cert).Build());
    }
}
