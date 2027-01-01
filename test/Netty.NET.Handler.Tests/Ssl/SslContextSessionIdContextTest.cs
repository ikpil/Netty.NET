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
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;

namespace Netty.NET.Handler.Tests.Ssl;

public class SslContextSessionIdContextTest : IClassFixture<SslContextSessionIdContextTest.Certificates>
{
    public sealed class Certificates : IDisposable
    {
        internal readonly X509Certificate2[] ChainA;
        internal readonly X509Certificate2[] ChainB;
        internal readonly AsymmetricAlgorithm KeyB;

        public Certificates()
        {
            var a = new CertificateBuilder().Rsa2048().Subject("cn=a").SetIsCertificateAuthority(true).BuildSelfSigned();
            var b = new CertificateBuilder().Rsa2048().Subject("cn=b").SetIsCertificateAuthority(true).BuildSelfSigned();
            using var keyA = (AsymmetricAlgorithm)a.GetKeyPair();
            ChainA = [a.GetCertificate()];
            ChainB = [b.GetCertificate()];
            KeyB = (AsymmetricAlgorithm)b.GetKeyPair();
        }

        public void Dispose()
        {
            ChainA[0].Dispose();
            ChainB[0].Dispose();
            KeyB.Dispose();
        }
    }

    private readonly X509Certificate2[] _chainA;
    private readonly X509Certificate2[] _chainB;
    private readonly AsymmetricAlgorithm _key;

    public SslContextSessionIdContextTest(Certificates certificates)
    {
        _chainA = certificates.ChainA;
        _chainB = certificates.ChainB;
        _key = certificates.KeyB;
    }

    private static SessionIdContextBuilder NewBuilder(ClientAuth clientAuth)
    {
        return new SessionIdContextBuilder().SetSeed("test-seed"u8.ToArray()).SetClientAuth(clientAuth);
    }

    private static byte[] Derive(ClientAuth clientAuth, X509Certificate2[] keyCertChain, X509Certificate2[] trustCerts)
    {
        return NewBuilder(clientAuth).SetKeyCertificateChain(keyCertChain).SetTrustedCertificates(trustCerts).Build();
    }

    [Fact]
    public void CredentialIdentityAndContextLifetime()
    {
        Assert.SkipUnless(IOpenSslCredential.IsAvailable(), "Requires BoringSSL credentials.");
        var credential = OpenSslCredentialBuilder.ForX509(_key, _chainB).Build();
        var other = OpenSslCredentialBuilder.ForX509(_key, _chainB).Build();
        try
        {
            var builder = SslContextBuilder.ForServer(_key, _chainB).SslProvider(SslProvider.OPENSSL_REFCNT);
            byte[] initial = builder.SessionIdContextBuilder().Build();
            builder.AddCredential(credential);
            Assert.Equal(1, credential.RefCnt());
            var server = (ReferenceCountedOpenSslContext)builder.Build();
            try
            {
                Assert.Equal(2, credential.RefCnt());
                byte[] id = builder.SessionIdContextBuilder().Build();
                Assert.NotEqual(initial, id);
                Assert.Equal(id, builder.SessionIdContextBuilder().SetCredentials([credential]).Build());
                Assert.NotEqual(id, builder.SessionIdContextBuilder().SetCredentials([other]).Build());

                var client = (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
                    .SslProvider(SslProvider.OPENSSL).AddCredential(credential).Build();
                try
                {
                    Assert.Equal(3, credential.RefCnt());
                }
                finally
                {
                    client.Release();
                }
            }
            finally
            {
                server.Release();
            }

            Assert.Equal(1, credential.RefCnt());
        }
        finally
        {
            credential.Release();
            other.Release();
        }
    }

    [Fact]
    public void IdenticalConfigurationsDeriveTheSameId()
    {
        byte[] id = Derive(ClientAuth.REQUIRE, _chainA, _chainB);
        Assert.Equal(32, id.Length);
        Assert.Equal(id, Derive(ClientAuth.REQUIRE, [.. _chainA], [.. _chainB]));
    }

    [Fact]
    public void DifferentClientAuthDerivesDifferentIds()
    {
        byte[] none = Derive(ClientAuth.NONE, _chainA, null);
        byte[] optional = Derive(ClientAuth.OPTIONAL, _chainA, null);
        byte[] require = Derive(ClientAuth.REQUIRE, _chainA, null);
        Assert.NotEqual(none, optional);
        Assert.NotEqual(none, require);
        Assert.NotEqual(optional, require);
    }

    [Fact]
    public void DifferentServerCertificatesDeriveDifferentIds()
    {
        Assert.NotEqual(Derive(ClientAuth.REQUIRE, _chainA, _chainA), Derive(ClientAuth.REQUIRE, _chainB, _chainA));
    }

    [Fact]
    public void DifferentTrustConfigurationsDeriveDifferentIds()
    {
        byte[] trustA = Derive(ClientAuth.REQUIRE, _chainA, _chainA);
        byte[] trustB = Derive(ClientAuth.REQUIRE, _chainA, _chainB);
        byte[] trustDefault = Derive(ClientAuth.REQUIRE, _chainA, null);
        Assert.NotEqual(trustA, trustB);
        Assert.NotEqual(trustA, trustDefault);
        Assert.NotEqual(trustB, trustDefault);
    }

    [Fact]
    public void CertificatesInDifferentFieldsDoNotCollide()
    {
        Assert.NotEqual(Derive(ClientAuth.REQUIRE, _chainA, _chainB), Derive(ClientAuth.REQUIRE, _chainB, _chainA));
    }

    [Fact]
    public void SameTrustManagerDerivesTheSameId()
    {
        var tm = new object();
        Assert.Equal(NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).SetTrustManager(tm).Build(),
            NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).SetTrustManager(tm).Build());
    }

    [Fact]
    public void DifferentTrustManagersDeriveDifferentIds()
    {
        Assert.NotEqual(NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).SetTrustManager(new object()).Build(),
            NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).SetTrustManager(new object()).Build());
        Assert.NotEqual(NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).SetTrustManager(new object()).Build(),
            Derive(ClientAuth.REQUIRE, _chainA, null));
    }

    [Fact]
    public void SameKeyManagerDerivesTheSameIdAndDifferentOnesDoNot()
    {
        var km = new object();
        Assert.Equal(NewBuilder(ClientAuth.NONE).SetKeyManager(km).Build(),
            NewBuilder(ClientAuth.NONE).SetKeyManager(km).Build());
        Assert.NotEqual(NewBuilder(ClientAuth.NONE).SetKeyManager(km).Build(),
            NewBuilder(ClientAuth.NONE).SetKeyManager(new object()).Build());
    }

    [Fact]
    public void NullTrustSettersClearTrustMaterial()
    {
        byte[] noTrust = NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA).Build();
        Assert.Equal(noTrust, NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA)
            .SetTrustManager(new object()).SetTrustManager(null).Build());
        Assert.Equal(noTrust, NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA)
            .SetTrustManager(new object()).SetTrustManagerFactory(null).Build());
        Assert.Equal(noTrust, NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA)
            .SetTrustedCertificates(_chainB).SetTrustedCertificates(null).Build());
        Assert.Equal(noTrust, NewBuilder(ClientAuth.REQUIRE).SetKeyCertificateChain(_chainA)
            .SetTrustedCertificates(_chainB).SetTrustManager(null).Build());
    }

    [Fact]
    public void NullKeySettersClearLocalIdentityMaterial()
    {
        byte[] noKey = NewBuilder(ClientAuth.NONE).SetTrustedCertificates(_chainB).Build();
        Assert.Equal(noKey, NewBuilder(ClientAuth.NONE).SetTrustedCertificates(_chainB)
            .SetKeyManager(new object()).SetKeyManager(null).Build());
        Assert.Equal(noKey, NewBuilder(ClientAuth.NONE).SetTrustedCertificates(_chainB)
            .SetKeyManager(new object()).SetKeyManagerFactory(null).Build());
        Assert.Equal(noKey, NewBuilder(ClientAuth.NONE).SetTrustedCertificates(_chainB)
            .SetKeyCertificateChain(_chainA).SetKeyCertificateChain(null).Build());
        Assert.Equal(noKey, NewBuilder(ClientAuth.NONE).SetTrustedCertificates(_chainB)
            .SetKeyCertificateChain(_chainA).SetKeyManager(null).Build());
    }

    [Fact]
    public void SslContextBuilderAcceptsNullMaterial()
    {
        SslContextBuilder.ForClient().KeyManager((AsymmetricAlgorithm)null, (X509Certificate2[])null);
        SslContextBuilder.ForClient().KeyManager((AsymmetricAlgorithm)null, (string)null, (X509Certificate2[])null);
        SslContextBuilder.ForClient().KeyManager((SslStreamCertificateContext)null);
        SslContextBuilder.ForClient().KeyManager((LocalCertificateSelectionCallback)null);
        SslContextBuilder.ForClient().TrustManager((X509Certificate2[])null);
        SslContextBuilder.ForClient().TrustManager((X509ChainPolicy)null);
        SslContextBuilder.ForClient().TrustManager((RemoteCertificateValidationCallback)null);
    }

    [Fact]
    public void SslContextBuilderResetToNullClearsTrustMaterial()
    {
        byte[] fresh = SslContextBuilder.ForClient().SessionIdContextBuilder().Build();
        Assert.Equal(fresh, SslContextBuilder.ForClient().TrustManager((_, _, _, _) => false)
            .TrustManager((RemoteCertificateValidationCallback)null).SessionIdContextBuilder().Build());
        Assert.Equal(fresh, SslContextBuilder.ForClient().TrustManager(_chainB)
            .TrustManager((X509ChainPolicy)null).SessionIdContextBuilder().Build());
        Assert.Equal(fresh, SslContextBuilder.ForClient().TrustManager(_chainB)
            .TrustManager((X509Certificate2[])null).SessionIdContextBuilder().Build());
    }

    [Fact]
    public void SslContextBuilderResetToNullClearsKeyMaterial()
    {
        byte[] fresh = SslContextBuilder.ForClient().SessionIdContextBuilder().Build();
        Assert.Equal(fresh, SslContextBuilder.ForClient().KeyManager((_, _, _, _, _) => null)
            .KeyManager((LocalCertificateSelectionCallback)null).SessionIdContextBuilder().Build());
        Assert.Equal(fresh, SslContextBuilder.ForClient().KeyManager(_key, _chainB)
            .KeyManager((SslStreamCertificateContext)null).SessionIdContextBuilder().Build());
        Assert.Equal(fresh, SslContextBuilder.ForClient().KeyManager(_key, _chainB)
            .KeyManager((AsymmetricAlgorithm)null, (X509Certificate2[])null).SessionIdContextBuilder().Build());
    }

    [Fact]
    public void SslContextBuilderCopiesKeyCertChain()
    {
        X509Certificate2[] chain = [.. _chainB];
        var builder = SslContextBuilder.ForServer(_key, chain);
        byte[] before = builder.SessionIdContextBuilder().Build();
        chain[0] = _chainA[0];
        Assert.Equal(before, builder.SessionIdContextBuilder().Build());
    }
}
