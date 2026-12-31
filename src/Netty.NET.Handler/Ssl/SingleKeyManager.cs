/*
 * Copyright 2016 The Netty Project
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
using System.Security.Cryptography.X509Certificates;

namespace Netty.NET.Handler.Ssl;

// .NET has no KeyManagerFactory for a single certificate chain and private key.
internal sealed class SingleKeyManager : IX509KeyManager
{
    internal const string Alias = "key";
    private readonly X509Certificate2[] _chain;
    private readonly object _key;
    private readonly string _type;

    internal SingleKeyManager(X509Certificate2[] chain, object key)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(key);
        if (chain.Length == 0)
        {
            throw new ArgumentException("keyCertChain is empty", nameof(chain));
        }

        _chain = (X509Certificate2[])chain.Clone();
        _key = key;
        _type = chain[0].GetKeyAlgorithm() switch
        {
            "1.2.840.113549.1.1.1" => "RSA",
            "1.2.840.10045.2.1" => "EC",
            _ => throw new NotSupportedException("Unsupported certificate key algorithm")
        };
    }

    public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
    {
        return Array.IndexOf(keyTypes, _type) >= 0 ? ChooseServerAlias(_type, issuers) : null;
    }

    public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
    {
        if (keyType != _type)
        {
            return null;
        }

        if (issuers == null || issuers.Length == 0)
        {
            return Alias;
        }

        foreach (var cert in _chain)
        {
            foreach (var issuer in issuers)
            {
                if (cert.IssuerName.RawData.AsSpan().SequenceEqual(issuer.RawData))
                {
                    return Alias;
                }
            }
        }

        return null;
    }

    public X509Certificate2[] GetCertificateChain(string alias)
    {
        return alias == Alias ? (X509Certificate2[])_chain.Clone() : null;
    }

    public object GetPrivateKey(string alias)
    {
        if (alias != Alias)
        {
            return null;
        }

        return _key is Lazy<object> lazy ? lazy.Value : _key;
    }
}
