/*
 * Copyright 2019 The Netty Project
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

using System.Threading.Tasks;

namespace Netty.NET.Handler.Ssl;

/// <summary>Customize asynchronous TLS signing and RSA decryption on BoringSSL or AWS-LC.</summary>
public interface IOpenSslAsyncPrivateKeyMethod
{
    const int SSL_SIGN_RSA_PKCS1_SHA1 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PKCS1_SHA1;
    const int SSL_SIGN_RSA_PKCS1_SHA256 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PKCS1_SHA256;
    const int SSL_SIGN_RSA_PKCS1_SHA384 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PKCS1_SHA384;
    const int SSL_SIGN_RSA_PKCS1_SHA512 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PKCS1_SHA512;
    const int SSL_SIGN_ECDSA_SHA1 = IOpenSslPrivateKeyMethod.SSL_SIGN_ECDSA_SHA1;
    const int SSL_SIGN_ECDSA_SECP256R1_SHA256 = IOpenSslPrivateKeyMethod.SSL_SIGN_ECDSA_SECP256R1_SHA256;
    const int SSL_SIGN_ECDSA_SECP384R1_SHA384 = IOpenSslPrivateKeyMethod.SSL_SIGN_ECDSA_SECP384R1_SHA384;
    const int SSL_SIGN_ECDSA_SECP521R1_SHA512 = IOpenSslPrivateKeyMethod.SSL_SIGN_ECDSA_SECP521R1_SHA512;
    const int SSL_SIGN_RSA_PSS_RSAE_SHA256 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PSS_RSAE_SHA256;
    const int SSL_SIGN_RSA_PSS_RSAE_SHA384 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PSS_RSAE_SHA384;
    const int SSL_SIGN_RSA_PSS_RSAE_SHA512 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PSS_RSAE_SHA512;
    const int SSL_SIGN_ED25519 = IOpenSslPrivateKeyMethod.SSL_SIGN_ED25519;
    const int SSL_SIGN_RSA_PKCS1_MD5_SHA1 = IOpenSslPrivateKeyMethod.SSL_SIGN_RSA_PKCS1_MD5_SHA1;

    /// <summary>Sign the supplied message with the requested TLS signature scheme. Never return null.</summary>
    Task<byte[]> Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input);

    /// <summary>Decrypt the supplied RSA input. Never return null.</summary>
    Task<byte[]> Decrypt(IOpenSslEngine engine, byte[] input);
}
