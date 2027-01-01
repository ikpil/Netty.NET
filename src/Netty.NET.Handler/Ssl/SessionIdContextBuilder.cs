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
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Netty.NET.Handler.Ssl;

internal sealed class SessionIdContextBuilder
{
    // ConditionalWeakTable uses reference identity without keeping managers alive.
    private static readonly ConditionalWeakTable<object, byte[]> IdentityHashes = new();
    private byte[] _sessionIdContextOverride;
    private byte[] _seed;
    private IOpenSslCredential[] _credentials;
    private ClientAuth? _clientAuth;
    private object _keyManagerInstance;
    private X509Certificate2[] _keyCertChainDecoded;
    private object _trustManagerInstance;
    private X509Certificate2[] _trustedCertsDecoded;

    internal SessionIdContextBuilder SetSessionIdContextOverride(byte[] value)
    {
        if (value is { Length: > 32 })
        {
            throw new ArgumentException("Session Id Context can be at most 32 bytes", nameof(value));
        }

        _sessionIdContextOverride = value;
        return this;
    }

    internal SessionIdContextBuilder SetSeed(byte[] seed)
    {
        _seed = seed;
        return this;
    }

    internal SessionIdContextBuilder SetClientAuth(ClientAuth? clientAuth)
    {
        _clientAuth = clientAuth;
        return this;
    }

    internal SessionIdContextBuilder SetCredentials(IOpenSslCredential[] credentials)
    {
        _credentials = credentials;
        return this;
    }

    internal SessionIdContextBuilder SetKeyManagerFactory(object factory)
    {
        return SetKeyManager(factory);
    }

    internal SessionIdContextBuilder SetKeyManager(object keyManager)
    {
        _keyManagerInstance = keyManager;
        _keyCertChainDecoded = null;
        return this;
    }

    internal SessionIdContextBuilder SetKeyCertificateChain(X509Certificate2[] chain)
    {
        _keyCertChainDecoded = chain;
        _keyManagerInstance = null;
        return this;
    }

    internal SessionIdContextBuilder SetTrustManagerFactory(object factory)
    {
        return SetTrustManager(factory);
    }

    internal SessionIdContextBuilder SetTrustManager(object trustManager)
    {
        _trustManagerInstance = trustManager;
        _trustedCertsDecoded = null;
        return this;
    }

    internal SessionIdContextBuilder SetTrustedCertificates(X509Certificate2[] certs)
    {
        _trustedCertsDecoded = certs;
        _trustManagerInstance = null;
        return this;
    }

    internal byte[] Build()
    {
        if (_sessionIdContextOverride != null)
        {
            return _sessionIdContextOverride;
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Update(digest, _seed);
        Update(digest, (int?)_clientAuth ?? -1);

        // Credentials domain. Empty arrays and null are equivalent.
        Update(digest, _credentials?.Length ?? 0);
        if (_credentials != null)
        {
            foreach (IOpenSslCredential credential in _credentials)
            {
                UpdateWithIdentityHash(digest, credential);
            }
        }

        // Local identity domain. The certificate chain already identifies the private key.
        Update(digest, -2);
        if (_keyManagerInstance != null)
        {
            UpdateWithIdentityHash(digest, _keyManagerInstance);
        }
        else if (_keyCertChainDecoded != null)
        {
            Update(digest, _keyCertChainDecoded);
        }

        // Trust domain.
        Update(digest, -3);
        if (_trustManagerInstance != null)
        {
            UpdateWithIdentityHash(digest, _trustManagerInstance);
        }
        else if (_trustedCertsDecoded != null)
        {
            Update(digest, _trustedCertsDecoded);
        }

        return digest.GetHashAndReset();
    }

    private static void UpdateWithIdentityHash(IncrementalHash digest, object value)
    {
        digest.AppendData(IdentityHashes.GetValue(value, static _ => RandomNumberGenerator.GetBytes(32)));
    }

    private static void Update(IncrementalHash digest, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        digest.AppendData(bytes);
    }

    private static void Update(IncrementalHash digest, byte[] value)
    {
        Update(digest, value?.Length ?? -1);
        if (value != null)
        {
            digest.AppendData(value);
        }
    }

    private static void Update(IncrementalHash digest, X509Certificate2[] certs)
    {
        Update(digest, certs.Length);
        foreach (var cert in certs)
        {
            try
            {
                Update(digest, cert?.RawData);
            }
            catch (CryptographicException)
            {
                UpdateWithIdentityHash(digest, cert);
            }
        }
    }
}
