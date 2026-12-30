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

using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class ExtendedTrustManagerVerifyCallback : AbstractCertificateVerifier
{
    private readonly IX509ExtendedTrustManager _manager;
    private readonly bool _server;

    internal ExtendedTrustManagerVerifyCallback(OpenSslEngineMap engines, IX509ExtendedTrustManager manager, bool server)
        : base(engines)
    {
        _manager = manager;
        _server = server;
    }

    protected override void Verify(SSL.Connection engine, X509Certificate2[] peerCerts, string auth)
    {
        if (_server)
        {
            _manager.CheckClientTrusted(peerCerts, auth, engine);
        }
        else
        {
            _manager.CheckServerTrusted(peerCerts, auth, engine);
        }
    }
}
