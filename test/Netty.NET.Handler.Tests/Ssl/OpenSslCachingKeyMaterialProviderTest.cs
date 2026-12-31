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

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslCachingKeyMaterialProviderTest : OpenSslKeyMaterialProviderTest
{
    private protected override OpenSslKeyMaterialProvider NewMaterialProvider(IX509KeyManager manager, string password)
    {
        return new OpenSslCachingKeyMaterialProvider(manager, password, int.MaxValue);
    }

    [Fact]
    public void TestMaterialCached()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var certificate = LoadCertificate();
        using AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey();
        var provider = NewMaterialProvider(new SingleKeyManager(ExistingAlias, key, [certificate]), Password);
        var allocator = UnpooledByteBufAllocator.Default;

        IOpenSslKeyMaterial material = provider.ChooseKeyMaterial(allocator, ExistingAlias);
        Assert.NotNull(material);
        Assert.False(material.CertificateChainAddress().IsInvalid);
        Assert.False(material.PrivateKeyAddress().IsInvalid);
        Assert.Equal(3, material.RefCnt());

        IOpenSslKeyMaterial material2 = provider.ChooseKeyMaterial(allocator, ExistingAlias);
        Assert.NotNull(material2);
        Assert.Equal(material.CertificateChainAddress(), material2.CertificateChainAddress());
        Assert.Equal(material.PrivateKeyAddress(), material2.PrivateKeyAddress());
        Assert.Equal(4, material.RefCnt());
        Assert.Equal(4, material2.RefCnt());

        Assert.False(material.Release());
        Assert.False(material2.Release());

        // After this the material should have been released.
        provider.Destroy();

        Assert.Equal(0, material.RefCnt());
        Assert.Equal(0, material2.RefCnt());
    }

    [Fact]
    public void TestCacheForSunX509()
    {
        using var certificate = LoadCertificate();
        var factory = new OpenSslCachingX509KeyManagerFactory(
            SslStreamCertificateContext.Create(certificate, null, offline: true));
        OpenSslKeyMaterialProvider provider = factory.NewProvider(Password);
        try
        {
            Assert.IsType<OpenSslCachingKeyMaterialProvider>(provider);
        }
        finally
        {
            provider.Destroy();
        }
    }

    [Fact]
    public void TestNotCacheForX509()
    {
        using var certificate = LoadCertificate();
        var factory = new OpenSslCachingX509KeyManagerFactory((_, _) => certificate);
        using AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey();
        var selected = new SingleKeyManager(ExistingAlias, key, [certificate]);
        OpenSslKeyMaterialProvider provider = factory.NewProvider(Password, selected);
        try
        {
            Assert.IsNotType<OpenSslCachingKeyMaterialProvider>(provider);
        }
        finally
        {
            provider.Destroy();
        }
    }

    [Fact]
    public void TestStaleEntriesEvictedWhenCacheFull()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var certificate = LoadCertificate();
        using AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey();
        var rotatableKeyManager = new RotatableKeyManager(new SingleKeyManager(ExistingAlias, key, [certificate]));
        var provider = new OpenSslCachingKeyMaterialProvider(rotatableKeyManager, Password, 1);
        var allocator = UnpooledByteBufAllocator.Default;

        // Populate the cache with the old alias.
        IOpenSslKeyMaterial material = provider.ChooseKeyMaterial(allocator, "old-key");
        Assert.NotNull(material);
        Assert.Equal(1, provider.CacheSize());
        material.Release();

        // Simulate cert rotation: old alias is gone, new alias takes over.
        rotatableKeyManager.Rotate();

        // Loading the new key into a full cache evicts the old alias.
        IOpenSslKeyMaterial newMaterial = provider.ChooseKeyMaterial(allocator, "new-key");
        Assert.NotNull(newMaterial);
        Assert.Equal(1, provider.CacheSize());
        newMaterial.Release();

        provider.Destroy();
    }

    private sealed class RotatableKeyManager : IX509KeyManager
    {
        private readonly IX509KeyManager manager;
        private string currentAlias = "old-key";

        internal RotatableKeyManager(IX509KeyManager manager)
        {
            this.manager = manager;
        }

        internal void Rotate()
        {
            currentAlias = "new-key";
        }

        public X509Certificate2[] GetCertificateChain(string alias)
        {
            return currentAlias == alias ? manager.GetCertificateChain(ExistingAlias) : null;
        }

        public object GetPrivateKey(string alias)
        {
            return currentAlias == alias ? manager.GetPrivateKey(ExistingAlias) : null;
        }

        public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
        {
            return manager.ChooseClientAlias(keyTypes, issuers);
        }

        public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
        {
            return manager.ChooseServerAlias(keyType, issuers);
        }
    }
}
