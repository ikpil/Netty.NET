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
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslKeyMaterialManager
{
    internal const string KEY_TYPE_RSA = "RSA";
    internal const string KEY_TYPE_DH_RSA = "DH_RSA";
    internal const string KEY_TYPE_EC = "EC";
    internal const string KEY_TYPE_EC_EC = "EC_EC";
    internal const string KEY_TYPE_EC_RSA = "EC_RSA";
    internal const string KEY_TYPE_EDDSA = "EdDSA";

    private const int TYPE_RSA = 1;
    private const int TYPE_DH_RSA = 1 << 1;
    private const int TYPE_EC = 1 << 2;
    private const int TYPE_EC_EC = 1 << 3;
    private const int TYPE_EC_RSA = 1 << 4;
    private const int TYPE_EDDSA = 1 << 5;

    private readonly OpenSslKeyMaterialProvider _provider;
    private readonly bool _hasTmpDhKeys;

    internal OpenSslKeyMaterialManager(OpenSslKeyMaterialProvider provider, bool hasTmpDhKeys)
    {
        _provider = provider;
        _hasTmpDhKeys = hasTmpDhKeys;
    }

    internal void SetKeyMaterialServerSide(SSL.Connection engine)
    {
        // TLS 1.3 cipher suites do not specify an authentication method.
        if (SSL.GetVersionInt(engine) == 0x0304)
        {
            int seenTypes = 0;
            foreach (string name in SSL.GetSigAlgs(engine) ?? Array.Empty<string>())
            {
                string algorithm = SignatureAlgorithmConverter.ToJavaName(name);
                int typeBit = algorithm == null ? 0 : ResolveSignatureAlgorithmKeyTypeBit(algorithm);
                if (typeBit == 0 || (seenTypes & typeBit) != 0)
                {
                    continue;
                }

                seenTypes |= typeBit;
                string alias = ChooseServerAlias(engine, KeyTypeString(typeBit));
                if (alias != null)
                {
                    SetKeyMaterial(engine, alias);
                    return;
                }
            }
        }

        string[] authMethods = SSL.AuthenticationMethods(engine);
        if (authMethods.Length == 0)
        {
            throw new AuthenticationException("Unable to find key material");
        }

        int seenAuthTypes = 0;
        foreach (string authMethod in authMethods)
        {
            int typeBit = ResolveKeyTypeBit(authMethod);
            if (typeBit == 0 || (seenAuthTypes & typeBit) != 0)
            {
                continue;
            }

            seenAuthTypes |= typeBit;
            string alias = ChooseServerAlias(engine, KeyTypeString(typeBit));
            if (alias != null)
            {
                SetKeyMaterial(engine, alias);
                return;
            }
        }

        if (_hasTmpDhKeys && authMethods.Length == 1 && authMethods[0] is "DH_anon" or "ECDH_anon")
        {
            return;
        }

        throw new AuthenticationException("Unable to find key material for auth method(s): ["
            + string.Join(", ", authMethods) + "]");
    }

    private static int ResolveSignatureAlgorithmKeyTypeBit(string algorithm)
    {
        if (algorithm is "Ed25519" or "Ed448")
        {
            return TYPE_EDDSA;
        }

        if (algorithm.EndsWith("withECDSA", StringComparison.Ordinal))
        {
            return TYPE_EC;
        }

        return algorithm.EndsWith("withRSA", StringComparison.Ordinal) ? TYPE_RSA : 0;
    }

    private static int ResolveKeyTypeBit(string authMethod)
    {
        return authMethod switch
        {
            "RSA" or "DHE_RSA" or "ECDHE_RSA" => TYPE_RSA,
            "DH_RSA" => TYPE_DH_RSA,
            "ECDHE_ECDSA" => TYPE_EC,
            "ECDH_ECDSA" => TYPE_EC_EC,
            "ECDH_RSA" => TYPE_EC_RSA,
            _ => 0
        };
    }

    private static string KeyTypeString(int typeBit)
    {
        return typeBit switch
        {
            TYPE_RSA => KEY_TYPE_RSA,
            TYPE_DH_RSA => KEY_TYPE_DH_RSA,
            TYPE_EC => KEY_TYPE_EC,
            TYPE_EC_EC => KEY_TYPE_EC_EC,
            TYPE_EC_RSA => KEY_TYPE_EC_RSA,
            TYPE_EDDSA => KEY_TYPE_EDDSA,
            _ => null
        };
    }

    internal void SetKeyMaterialClientSide(SSL.Connection engine, string[] keyTypes, X500DistinguishedName[] issuer)
    {
        string alias = ChooseClientAlias(engine, keyTypes, issuer);
        if (alias != null)
        {
            SetKeyMaterial(engine, alias);
        }
    }

    private void SetKeyMaterial(SSL.Connection engine, string alias)
    {
        IOpenSslKeyMaterial material = null;
        try
        {
            material = _provider.ChooseKeyMaterial(UnpooledByteBufAllocator.Default, alias);
            if (material == null)
            {
                return;
            }

            if (engine.ExtendedSession != null)
            {
                engine.ExtendedSession.Engine.SetKeyMaterial(material);
            }
            else
            {
                SSL.SetKeyMaterial(engine, material.CertificateChainAddress(), material.PrivateKeyAddress());
                engine.LocalCertificates = material.CertificateChain();
            }
        }
        catch (Exception cause) when (cause is not AuthenticationException)
        {
            throw new AuthenticationException(cause.Message, cause);
        }
        finally
        {
            material?.Release();
        }
    }

    private string ChooseClientAlias(SSL.Connection engine, string[] keyTypes, X500DistinguishedName[] issuer)
    {
        IX509KeyManager manager = _provider.KeyManager();
        return manager is IX509ExtendedKeyManager extended
            ? extended.ChooseEngineClientAlias(keyTypes, issuer, engine)
            : manager.ChooseClientAlias(keyTypes, issuer);
    }

    private string ChooseServerAlias(SSL.Connection engine, string type)
    {
        IX509KeyManager manager = _provider.KeyManager();
        return manager is IX509ExtendedKeyManager extended
            ? extended.ChooseEngineServerAlias(type, null, engine)
            : manager.ChooseServerAlias(type, null);
    }
}
