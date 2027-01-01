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

using System.Security.Cryptography;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;

namespace Netty.NET.Handler.Tests.Ssl;

public class ReferenceCountedOpenSslContextTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TlsFalseStartIsStoredPerContext(bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        var bundle = new CertificateBuilder().Subject("cn=localhost").SetIsCertificateAuthority(true).BuildSelfSigned();
        using var certificate = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();

        CheckTlsFalseStart(SslContextBuilder.ForClient().SslProvider(provider));
        CheckTlsFalseStart(SslContextBuilder.ForServer(key, certificate).SslProvider(provider));
    }

    private static void CheckTlsFalseStart(SslContextBuilder builder)
    {
        var initial = (ReferenceCountedOpenSslContext)builder.Build();
        ReferenceCountedOpenSslContext enabled = null;
        ReferenceCountedOpenSslContext disabled = null;

        try
        {
            enabled = (ReferenceCountedOpenSslContext)builder.Option(OpenSslContextOption.TLS_FALSE_START, true).Build();
            disabled = (ReferenceCountedOpenSslContext)builder.Option(OpenSslContextOption.TLS_FALSE_START, false).Build();

            Assert.False(initial.TlsFalseStart);
            Assert.True(enabled.TlsFalseStart);
            Assert.False(disabled.TlsFalseStart);
        }
        finally
        {
            disabled?.Release();
            enabled?.Release();
            initial.Release();
        }
    }

    [Fact]
    public void TestMaxCertificateListBytesFloor()
    {
        Assert.Equal(-1, ReferenceCountedOpenSslContext.MaxCertificateListBytes(-1));
        Assert.Equal(0, ReferenceCountedOpenSslContext.MaxCertificateListBytes(0));
        Assert.Equal(16 * 1024, ReferenceCountedOpenSslContext.MaxCertificateListBytes(1));
        Assert.Equal(16 * 1024, ReferenceCountedOpenSslContext.MaxCertificateListBytes(16 * 1024));
        Assert.Equal(16 * 1024 + 1, ReferenceCountedOpenSslContext.MaxCertificateListBytes(16 * 1024 + 1));
    }
}
