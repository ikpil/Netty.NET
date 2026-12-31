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
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Tcnative;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// Prepares key material for every alias when an OpenSSL context creates its provider.
/// Initialize once and keep the certificate available while creating contexts.
/// </summary>
public sealed class OpenSslX509KeyManagerFactory : IOpenSslKeyManagerFactory, IDisposable
{
    private ProviderFactory _providerFactory;
    private OpenSslPrivateKey _nativeKey;

    public static OpenSslX509KeyManagerFactory NewEngineBased(FileInfo certificateChain, string password)
    {
        return NewEngineBased(SslContext.ToX509Certificates(certificateChain), password);
    }

    public static OpenSslX509KeyManagerFactory NewEngineBased(X509Certificate2[] certificateChain, string password)
    {
        ArgumentNullException.ThrowIfNull(certificateChain);
        OpenSsl.EnsureAvailability();
        OpenSslPrivateKey key;
        try
        {
            key = new OpenSslPrivateKey(SSL.LoadPrivateKeyFromEngine(SingleKeyManager.Alias, password));
        }
        catch (Exception cause)
        {
            throw new CryptographicException("Unable to load key from engine", cause);
        }

        return NewNativeFactory(certificateChain, key, password);
    }

    public static OpenSslX509KeyManagerFactory NewKeyless(FileInfo certificateChain)
    {
        return NewKeyless(SslContext.ToX509Certificates(certificateChain));
    }

    public static OpenSslX509KeyManagerFactory NewKeyless(IOStream certificateChain)
    {
        return NewKeyless(SslContext.ToX509Certificates(certificateChain));
    }

    /// <summary>
    /// Provide the certificate chain without a local private key. A handshake
    /// requires an external signing method supported by the TLS backend.
    /// </summary>
    public static OpenSslX509KeyManagerFactory NewKeyless(params X509Certificate2[] certificateChain)
    {
        ArgumentNullException.ThrowIfNull(certificateChain);
        OpenSsl.EnsureAvailability();
        return NewNativeFactory(certificateChain, new OpenSslPrivateKey(null), null);
    }

    private static OpenSslX509KeyManagerFactory NewNativeFactory(X509Certificate2[] chain,
        OpenSslPrivateKey key, string password)
    {
        var factory = new OpenSslX509KeyManagerFactory { _nativeKey = key };
        try
        {
            factory.Init(new SingleKeyManager(chain, key), password, SingleKeyManager.Alias);
            return factory;
        }
        catch
        {
            factory.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _nativeKey, null)?.Release();
    }

    public void Init(SslStreamCertificateContext factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Initialize(new ProviderFactory(factory, null, null, [SingleKeyManager.Alias]));
    }

    /// <summary>
    /// Snapshot the aliases of an initialized key store. The caller owns the certificate contexts.
    /// </summary>
    public void Init(IReadOnlyDictionary<string, SslStreamCertificateContext> keyStore)
    {
        ArgumentNullException.ThrowIfNull(keyStore);
        var entries = new Dictionary<string, SslStreamCertificateContext>(keyStore, StringComparer.Ordinal);
        if (entries.Count == 0)
        {
            throw new ArgumentException("No aliases found", nameof(keyStore));
        }

        foreach (var certificate in entries.Values)
        {
            ArgumentNullException.ThrowIfNull(certificate);
        }

        Initialize(new ProviderFactory(null, null, null, entries.Keys.ToArray(), () => new KeyStoreManager(entries)));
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
        string password, string[] aliases, Func<KeyStoreManager> newManager = null)
    {
        internal SslStreamCertificateContext Factory { get; } = factory;

        internal OpenSslKeyMaterialProvider NewProvider()
        {
            if (newManager != null)
            {
                var store = newManager();
                try
                {
                    return new OpenSslPopulatedKeyMaterialProvider(store, password, aliases, store);
                }
                catch
                {
                    store.Dispose();
                    throw;
                }
            }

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

    private sealed class KeyStoreManager : IX509KeyManager, IDisposable
    {
        private readonly Dictionary<string, SingleKeyManager> _entries = new(StringComparer.Ordinal);
        private readonly List<AsymmetricAlgorithm> _keys = new();

        internal KeyStoreManager(Dictionary<string, SslStreamCertificateContext> entries)
        {
            foreach (var (alias, context) in entries)
            {
                X509Certificate2 certificate = context.TargetCertificate;
                _entries.Add(alias, new SingleKeyManager([certificate, .. context.IntermediateCertificates],
                    new Lazy<object>(() => OpenKey(certificate))));
            }
        }

        private AsymmetricAlgorithm OpenKey(X509Certificate2 certificate)
        {
            var key = (AsymmetricAlgorithm)certificate.GetRSAPrivateKey() ?? certificate.GetECDsaPrivateKey()
                ?? throw new CryptographicException("An RSA or ECDSA private key is required.");
            _keys.Add(key);
            return key;
        }

        public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
        {
            foreach (string type in keyTypes)
            {
                string alias = ChooseServerAlias(type, issuers);
                if (alias != null)
                {
                    return alias;
                }
            }

            return null;
        }

        public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
        {
            foreach (var (alias, manager) in _entries)
            {
                if (manager.ChooseServerAlias(keyType, issuers) != null)
                {
                    return alias;
                }
            }

            return null;
        }

        public X509Certificate2[] GetCertificateChain(string alias)
        {
            return _entries.GetValueOrDefault(alias)?.GetCertificateChain(SingleKeyManager.Alias);
        }

        public object GetPrivateKey(string alias)
        {
            return _entries.GetValueOrDefault(alias)?.GetPrivateKey(SingleKeyManager.Alias);
        }

        public void Dispose()
        {
            foreach (var key in _keys)
            {
                key.Dispose();
            }

            _keys.Clear();
        }
    }

    private sealed class OpenSslPopulatedKeyMaterialProvider : OpenSslKeyMaterialProvider
    {
        private readonly Dictionary<string, object> _materialMap = new();
        private readonly IDisposable _ownedKey;

        internal OpenSslPopulatedKeyMaterialProvider(IX509KeyManager manager, string password,
            IEnumerable<string> aliases, IDisposable ownedKey = null)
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
