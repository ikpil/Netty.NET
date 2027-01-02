/*
 * Copyright 2021 The Netty Project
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

namespace Netty.NET.Handler.Ssl;

public static class OpenSslContextOption
{
    /// <summary>
    /// Request TLS False Start with BoringSSL and ALPN. Netty 4.2.21 stores this
    /// option on the context but does not apply it to the engine.
    /// </summary>
    public static readonly SslContextOption<bool> TLS_FALSE_START = SslContextOption.ValueOf<bool>("TLS_FALSE_START");

    /// <summary>Offload signing and RSA decryption to a private key method on BoringSSL or AWS-LC.</summary>
    public static readonly SslContextOption<IOpenSslPrivateKeyMethod> PRIVATE_KEY_METHOD =
        SslContextOption.ValueOf<IOpenSslPrivateKeyMethod>("PRIVATE_KEY_METHOD");

    /// <summary>Complete signing and RSA decryption asynchronously. Exclusive with PRIVATE_KEY_METHOD.</summary>
    public static readonly SslContextOption<IOpenSslAsyncPrivateKeyMethod> ASYNC_PRIVATE_KEY_METHOD =
        SslContextOption.ValueOf<IOpenSslAsyncPrivateKeyMethod>("ASYNC_PRIVATE_KEY_METHOD");

    /// <summary>
    /// Configure TLS 1.3 certificate compression in preference order. BoringSSL defaults
    /// to zlib in both directions. An explicit configuration takes precedence over
    /// jdk.tls.client.disableExtensions and jdk.tls.server.disableExtensions.
    /// Use an empty configuration to disable compression.
    /// </summary>
    public static readonly SslContextOption<OpenSslCertificateCompressionConfig> CERTIFICATE_COMPRESSION_ALGORITHMS =
        SslContextOption.ValueOf<OpenSslCertificateCompressionConfig>("CERTIFICATE_COMPRESSION_ALGORITHMS");

    /// <summary>Limit the peer certificate chain in bytes. Positive values below 16 KiB become 16 KiB.</summary>
    public static readonly SslContextOption<int> MAX_CERTIFICATE_LIST_BYTES =
        SslContextOption.ValueOf<int>("MAX_CERTIFICATE_LIST_BYTES");

    /// <summary>Set the temporary DH key length for this context.</summary>
    public static readonly SslContextOption<int> TMP_DH_KEYLENGTH = SslContextOption.ValueOf<int>("TMP_DH_KEYLENGTH");

    /// <summary>Set the groups in preference order, overriding jdk.tls.namedGroups.</summary>
    public static readonly SslContextOption<string[]> GROUPS = SslContextOption.ValueOf<string[]>("GROUPS");

    /// <summary>Run certificate callbacks as delegated handshake tasks.</summary>
    public static readonly SslContextOption<bool> USE_TASKS = SslContextOption.ValueOf<bool>("USE_TASKS");
}
