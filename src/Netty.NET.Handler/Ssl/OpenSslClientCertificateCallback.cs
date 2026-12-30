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
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Ssl.OpenSslKeyMaterialManager;
using static Netty.NET.Handler.Ssl.Tcnative.ICertificateCallback;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslClientCertificateCallback : ICertificateCallback
{
    private static readonly string[] SupportedKeyTypes =
    {
        KEY_TYPE_RSA, KEY_TYPE_DH_RSA, KEY_TYPE_EC, KEY_TYPE_EC_RSA, KEY_TYPE_EC_EC
    };

    private readonly OpenSslKeyMaterialManager _keyManagerHolder;

    internal OpenSslClientCertificateCallback(OpenSslKeyMaterialManager keyManagerHolder)
    {
        _keyManagerHolder = keyManagerHolder;
    }

    public void Handle(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] asn1DerEncodedPrincipals)
    {
        if (ssl == null || ssl.IsClosed)
        {
            return;
        }

        try
        {
            string[] keyTypes = SupportedClientKeyTypes(keyTypeBytes);
            X500DistinguishedName[] issuers = asn1DerEncodedPrincipals == null
                ? null
                : Array.ConvertAll(asn1DerEncodedPrincipals, bytes => new X500DistinguishedName(bytes));
            _keyManagerHolder.SetKeyMaterialClientSide(ssl, keyTypes, issuers);
        }
        catch (Exception cause)
        {
            ssl.State.CallbackFailure = cause;
            throw;
        }
    }

    private static string[] SupportedClientKeyTypes(byte[] clientCertificateTypes)
    {
        if (clientCertificateTypes == null)
        {
            return (string[])SupportedKeyTypes.Clone();
        }

        var result = new HashSet<string>(clientCertificateTypes.Length);
        foreach (byte code in clientCertificateTypes)
        {
            string keyType = ClientKeyType(code);
            if (keyType != null)
            {
                result.Add(keyType);
            }
        }

        return result.ToArray();
    }

    private static string ClientKeyType(byte clientCertificateType)
    {
        return clientCertificateType switch
        {
            TLS_CT_RSA_SIGN => KEY_TYPE_RSA,
            TLS_CT_RSA_FIXED_DH => KEY_TYPE_DH_RSA,
            TLS_CT_ECDSA_SIGN => KEY_TYPE_EC,
            TLS_CT_RSA_FIXED_ECDH => KEY_TYPE_EC_RSA,
            TLS_CT_ECDSA_FIXED_ECDH => KEY_TYPE_EC_EC,
            _ => null
        };
    }
}
