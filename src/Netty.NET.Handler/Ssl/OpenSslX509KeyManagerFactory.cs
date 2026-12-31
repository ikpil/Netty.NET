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
using System.Collections.Generic;
using System.Net.Security;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Common;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// Prepares key material for every alias when an OpenSSL context creates its provider.
/// Initialize once and keep the certificate available while creating contexts.
/// </summary>
public sealed class OpenSslX509KeyManagerFactory : IOpenSslKeyManagerFactory
{
    private ProviderFactory _providerFactory;

    public void Init(SslStreamCertificateContext factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Initialize(new ProviderFactory(factory, null, null, [SingleKeyManager.Alias]));
    }

    internal void Init(IX509KeyManager manager, string password, params string[] aliases)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (aliases.Length == 0)
        {
            throw new ArgumentException("No aliases found", nameof(aliases));
        }

        Initialize(new ProviderFactory(null, manager, string.IsNullOrEmpty(password) ? null : password,
            (string[])aliases.Clone()));
    }

    private void Initialize(ProviderFactory factory)
    {
        if (Interlocked.CompareExchange(ref _providerFactory, factory, null) != null)
        {
            throw new InvalidOperationException("Already initialized");
        }
    }

    private ProviderFactory GetProviderFactory()
    {
        return Volatile.Read(ref _providerFactory) ?? throw new InvalidOperationException("Init(...) not called yet");
    }

    internal SslStreamCertificateContext Factory => GetProviderFactory().Factory;

    internal OpenSslKeyMaterialProvider NewProvider()
    {
        return GetProviderFactory().NewProvider();
    }

    SslStreamCertificateContext IOpenSslKeyManagerFactory.Factory => Factory;

    private sealed class ProviderFactory(SslStreamCertificateContext factory, IX509KeyManager keyManager,
        string password, string[] aliases)
    {
        internal SslStreamCertificateContext Factory { get; } = factory;

        internal OpenSslKeyMaterialProvider NewProvider()
        {
            if (Factory == null)
            {
                return new OpenSslPopulatedKeyMaterialProvider(keyManager, password, aliases);
            }

            X509Certificate2 certificate = Factory.TargetCertificate;
            AsymmetricAlgorithm key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey()
                ?? certificate.GetECDsaPrivateKey()
                ?? throw new CryptographicException("An RSA or ECDSA private key is required.");
            try
            {
                var manager = new SingleKeyManager([certificate, .. Factory.IntermediateCertificates], key);
                return new OpenSslPopulatedKeyMaterialProvider(manager, password, aliases, key);
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }
    }

    private sealed class OpenSslPopulatedKeyMaterialProvider : OpenSslKeyMaterialProvider
    {
        private readonly Dictionary<string, object> _materialMap = new();
        private readonly AsymmetricAlgorithm _ownedKey;

        internal OpenSslPopulatedKeyMaterialProvider(IX509KeyManager manager, string password,
            IEnumerable<string> aliases, AsymmetricAlgorithm ownedKey = null)
            : base(manager, password)
        {
            bool initComplete = false;
            try
            {
                foreach (string alias in aliases)
                {
                    if (alias != null && !_materialMap.ContainsKey(alias))
                    {
                        try
                        {
                            _materialMap.Add(alias, base.ChooseKeyMaterial(UnpooledByteBufAllocator.Default, alias));
                        }
                        catch (Exception e)
                        {
                            // Defer the failure until this alias is selected.
                            _materialMap.Add(alias, ExceptionDispatchInfo.Capture(e));
                        }
                    }
                }

                if (_materialMap.Count == 0)
                {
                    throw new ArgumentException("materialMap is empty", nameof(aliases));
                }

                _ownedKey = ownedKey;
                initComplete = true;
            }
            finally
            {
                if (!initComplete)
                {
                    Destroy();
                }
            }
        }

        internal override IOpenSslKeyMaterial ChooseKeyMaterial(IByteBufAllocator allocator, string alias)
        {
            if (alias == null || !_materialMap.TryGetValue(alias, out object value) || value == null)
            {
                return null;
            }

            if (value is IOpenSslKeyMaterial material)
            {
                material.Retain();
                return material;
            }

            ((ExceptionDispatchInfo)value).Throw();
            return null;
        }

        internal override void Destroy()
        {
            try
            {
                foreach (object material in _materialMap.Values)
                {
                    ReferenceCountUtil.Release(material);
                }

                _materialMap.Clear();
            }
            finally
            {
                try
                {
                    base.Destroy();
                }
                finally
                {
                    _ownedKey?.Dispose();
                }
            }
        }
    }
}
