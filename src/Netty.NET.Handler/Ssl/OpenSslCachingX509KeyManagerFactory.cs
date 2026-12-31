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
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// Caches certificate chains and private keys by alias for the OpenSSL providers.
/// A cached alias must always identify the same chain and key. Selection callbacks
/// may return different identities on each handshake and are never cached.
/// </summary>
public sealed class OpenSslCachingX509KeyManagerFactory : IOpenSslKeyManagerFactory
{
    private const int DefaultMaxCachedEntries = 1024;
    private readonly int _maxCachedEntries;

    SslStreamCertificateContext IOpenSslKeyManagerFactory.Factory => Factory;

    internal SslStreamCertificateContext Factory { get; }
    internal ServerCertificateSelectionCallback Server { get; }
    internal LocalCertificateSelectionCallback Client { get; }

    public OpenSslCachingX509KeyManagerFactory(SslStreamCertificateContext factory)
        : this(factory, DefaultMaxCachedEntries)
    {
    }

    public OpenSslCachingX509KeyManagerFactory(SslStreamCertificateContext factory, int maxCachedEntries)
    {
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _maxCachedEntries = ObjectUtil.CheckPositive(maxCachedEntries, nameof(maxCachedEntries));
    }

    public OpenSslCachingX509KeyManagerFactory(ServerCertificateSelectionCallback server)
    {
        Server = server ?? throw new ArgumentNullException(nameof(server));
    }

    public OpenSslCachingX509KeyManagerFactory(LocalCertificateSelectionCallback client)
    {
        Client = client ?? throw new ArgumentNullException(nameof(client));
    }

    internal OpenSslKeyMaterialProvider NewProvider(string password, IX509KeyManager selected = null)
    {
        if (Factory == null)
        {
            // A callback's alias is local to the handshake, like the unstable aliases of X509KeyManagerImpl.
            ArgumentNullException.ThrowIfNull(selected);
            return new OpenSslKeyMaterialProvider(selected, password);
        }

        X509Certificate2 certificate = Factory.TargetCertificate;
        AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey()
            ?? certificate.GetECDsaPrivateKey()
            ?? throw new CryptographicException("An RSA or ECDSA private key is required.");
        try
        {
            var manager = new SingleKeyManager([certificate, .. Factory.IntermediateCertificates], key);
            return new OpenSslCachingKeyMaterialProvider(manager, password, _maxCachedEntries, key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }
}
