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

using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Netty.NET.Handler.Codec.Quic;

/**
 * An {@link SSLEngine} that can be used for QUIC.
 */
// This type carries per-connection TLS configuration and session information. MsQuic owns the handshake.
public abstract class QuicSslEngine
{

    protected QuicSslEngine()
    {
    }

    public abstract bool GetUseClientMode();

    public abstract string GetPeerHost();

    public abstract int GetPeerPort();

    public abstract SslClientAuthenticationOptions ClientAuthenticationOptions();

    public abstract SslServerAuthenticationOptions ServerAuthenticationOptions();

    public abstract string GetApplicationProtocol();

    public abstract X509Certificate2[] GetPeerCertificates();

    public abstract TlsCipherSuite GetCipherSuite();

    public abstract SslProtocols GetProtocol();
}
