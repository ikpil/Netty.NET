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

using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslKeyMaterialProviderTest
{
    protected const string Password = "example";
    protected const string ExistingAlias = "1";
    private const string NonExistingAlias = "nonexisting";

    protected X509Certificate2 LoadCertificate()
    {
        var flags = X509KeyStorageFlags.Exportable;
        if (!OperatingSystem.IsMacOS())
        {
            flags |= X509KeyStorageFlags.EphemeralKeySet;
        }

        return X509CertificateLoader.LoadPkcs12FromFile(
            ResourcesUtil.GetFile(GetType(), "mutual_auth_server.p12").FullName, Password, flags);
    }

    private protected virtual OpenSslKeyMaterialProvider NewMaterialProvider(IX509KeyManager manager, string password)
    {
        return new OpenSslKeyMaterialProvider(manager, password);
    }

    [Fact]
    public void TestChooseKeyMaterial()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var certificate = LoadCertificate();
        using AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey();
        OpenSslKeyMaterialProvider.ValidateKeyMaterialSupported([certificate], key, Password, false);
        var manager = new SingleKeyManager(ExistingAlias, key, [certificate]);
        var provider = NewMaterialProvider(manager, Password);
        var allocator = UnpooledByteBufAllocator.Default;
        Assert.Null(provider.ChooseKeyMaterial(allocator, NonExistingAlias));

        IOpenSslKeyMaterial material = provider.ChooseKeyMaterial(allocator, ExistingAlias);
        Assert.NotNull(material);
        Assert.False(material.CertificateChainAddress().IsInvalid);
        Assert.False(material.PrivateKeyAddress().IsInvalid);
        Assert.False(material.Release());
        provider.Destroy();
        Assert.Equal(0, material.RefCnt());
    }

    [Fact]
    public void TestChooseOpenSslPrivateKeyMaterial()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var privateKey = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "localhost_server.key"), null);
        Assert.NotNull(privateKey);
        byte[] pkcs8 = privateKey.ExportPkcs8PrivateKey();
        Assert.NotEmpty(pkcs8);
        CryptographicOperations.ZeroMemory(pkcs8);
        var certificates = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "localhost_server.pem"));
        Assert.NotNull(certificates);

        var allocator = UnpooledByteBufAllocator.Default;
        IntPtr bio = ReferenceCountedOpenSslContext.ToBIO(allocator, privateKey);
        OpenSslPrivateKey sslPrivateKey;
        try
        {
            sslPrivateKey = new OpenSslPrivateKey(SSL.ParsePrivateKey(bio, null));
        }
        finally
        {
            SSL.FreeBIO(bio);
        }

        var provider = new OpenSslKeyMaterialProvider(new SingleKeyManager("key", sslPrivateKey, certificates), null);
        IOpenSslKeyMaterial material = provider.ChooseKeyMaterial(allocator, "key");
        Assert.NotNull(material);
        Assert.Equal(2, sslPrivateKey.RefCnt());
        Assert.Equal(2, material.RefCnt());
        Assert.False(material.Release());
        Assert.Equal(2, sslPrivateKey.RefCnt());
        material = provider.ChooseKeyMaterial(allocator, "key");
        Assert.NotNull(material);
        Assert.Equal(2, sslPrivateKey.RefCnt());
        provider.Destroy();
        Assert.True(material.Release());
        Assert.True(sslPrivateKey.Release());
        Assert.Equal(0, sslPrivateKey.RefCnt());
        Assert.Equal(0, material.RefCnt());
        Assert.Null(((OpenSslPrivateKey.OpenSslPrivateKeyMaterial)material).certificateChain);

        foreach (var certificate in certificates)
        {
            certificate.Dispose();
        }
    }

    private protected sealed class SingleKeyManager : IX509KeyManager
    {
        private readonly string alias;
        private readonly object key;
        private readonly X509Certificate2[] chain;

        internal SingleKeyManager(string alias, object key, X509Certificate2[] chain)
        {
            this.alias = alias;
            this.key = key;
            this.chain = chain;
        }

        public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
        {
            return alias;
        }

        public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
        {
            return alias;
        }

        public X509Certificate2[] GetCertificateChain(string name)
        {
            return name == alias ? chain : null;
        }

        public object GetPrivateKey(string name)
        {
            return name == alias ? key : null;
        }
    }
}
