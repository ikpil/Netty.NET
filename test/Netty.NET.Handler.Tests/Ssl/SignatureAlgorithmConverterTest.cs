/*
 * Copyright 2018 The Netty Project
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

using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class SignatureAlgorithmConverterTest
{

    [Fact]
    public void TestWithEncryption()
    {
        Assert.Equal("SHA512withRSA", SignatureAlgorithmConverter.ToJavaName("sha512WithRSAEncryption"));
    }

    [Fact]
    public void TestWithDash()
    {
        Assert.Equal("SHA256withECDSA", SignatureAlgorithmConverter.ToJavaName("ecdsa-with-SHA256"));
    }

    [Fact]
    public void TestWithUnderscore()
    {
        Assert.Equal("SHA256withDSA", SignatureAlgorithmConverter.ToJavaName("dsa_with_SHA256"));
    }

    [Fact]
    public void TestBoringSSLOneUnderscore()
    {
        Assert.Equal("SHA256withECDSA", SignatureAlgorithmConverter.ToJavaName("ecdsa_sha256"));
    }

    [Fact]
    public void TestBoringSSLPkcs1()
    {
        Assert.Equal("SHA256withRSA", SignatureAlgorithmConverter.ToJavaName("rsa_pkcs1_sha256"));
    }

    [Fact]
    public void TestBoringSSLPSS()
    {
        Assert.Equal("SHA256withRSA", SignatureAlgorithmConverter.ToJavaName("rsa_pss_rsae_sha256"));
    }

    [Fact]
    public void TestEd25519()
    {
        Assert.Equal("Ed25519", SignatureAlgorithmConverter.ToJavaName("ed25519"));
    }

    [Fact]
    public void TestEd448()
    {
        Assert.Equal("Ed448", SignatureAlgorithmConverter.ToJavaName("ed448"));
    }

    [Fact]
    public void TestOpenSslEd25519()
    {
        Assert.Equal("Ed25519", SignatureAlgorithmConverter.ToJavaName("ED25519"));
    }

    [Fact]
    public void TestOpenSslEd448()
    {
        Assert.Equal("Ed448", SignatureAlgorithmConverter.ToJavaName("ED448"));
    }

    [Fact]
    public void TestEdDsaIgnoresCase()
    {
        foreach (string name in new[] { "ed25519", "ED25519", "Ed25519", "eD25519" })
        {
            Assert.Equal("Ed25519", SignatureAlgorithmConverter.ToJavaName(name));
        }

        foreach (string name in new[] { "ed448", "ED448", "Ed448", "eD448" })
        {
            Assert.Equal("Ed448", SignatureAlgorithmConverter.ToJavaName(name));
        }
    }

    [Fact]
    public void TestNamesWithoutJavaName()
    {
        Assert.Null(SignatureAlgorithmConverter.ToJavaName("rsassaPss"));
        Assert.Null(SignatureAlgorithmConverter.ToJavaName("dsaEncryption"));
        Assert.Null(SignatureAlgorithmConverter.ToJavaName("undefined"));
    }

    [Fact]
    public void TestKnownNamesMatchPattern()
    {
        string[] knownNames =
        {
            // BoringSSL / AWS-LC
            "ecdsa_sha1", "ecdsa_sha256", "ecdsa_sha384", "ecdsa_sha512",
            "rsa_pkcs1_sha1", "rsa_pkcs1_sha256", "rsa_pkcs1_sha384", "rsa_pkcs1_sha512",
            "rsa_pss_rsae_sha256", "rsa_pss_rsae_sha384", "rsa_pss_rsae_sha512",
            // OpenSSL
            "ecdsa-with-SHA1", "ecdsa-with-SHA224", "ecdsa-with-SHA256", "ecdsa-with-SHA384",
            "ecdsa-with-SHA512",
            "sha1WithRSAEncryption", "sha224WithRSAEncryption", "sha256WithRSAEncryption",
            "sha384WithRSAEncryption", "sha512WithRSAEncryption",
            "dsa_with_SHA256",
            "rsassaPss", "dsaEncryption", "undefined"
        };

        foreach (string name in knownNames)
        {
            Assert.Equal(SignatureAlgorithmConverter.ToJavaNameWithPattern(name),
                    SignatureAlgorithmConverter.ToJavaName(name));
        }
    }

    [Fact]
    public void TestUnlistedNameUsesPattern()
    {
        Assert.Equal("SHA224withDSA", SignatureAlgorithmConverter.ToJavaName("dsa_with_SHA224"));
        Assert.Equal("SHA3-256withECDSA", SignatureAlgorithmConverter.ToJavaName("ecdsa_with_SHA3-256"));
    }

    [Fact]
    public void TestInvalid()
    {
        Assert.Null(SignatureAlgorithmConverter.ToJavaName("ThisIsSomethingInvalid"));
    }
}
