/*
 * Copyright 2014 The Netty Project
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

using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslServerContext : ReferenceCountedOpenSslServerContext
{
    internal OpenSslServerContext(X509Certificate2[] trustCertCollection,
        IX509TrustManager trustManager, X509Certificate2[] keyCertChain, object key,
        string keyPassword, ICertificateCallback certificateCallback, IEnumerable<string> ciphers,
        ICipherSuiteFilter cipherFilter, long sessionCacheSize, long sessionTimeout,
        ClientAuth clientAuth, bool startTls,
        SessionIdContextBuilder sessionIdContext, bool? useTasks, string[] protocols,
        bool enableOcsp, ApplicationProtocolConfig apn,
        IOpenSslPrivateKeyMethod privateKeyMethod, IOpenSslAsyncPrivateKeyMethod asyncPrivateKeyMethod, string[] groups,
        int? maxCertificateList, bool tlsFalseStart,
        OpenSslCertificateCompressionConfig certCompressionConfig,
        List<IOpenSslCredential> credentials = null, int? tmpDhKeyLength = null)
        : base(trustCertCollection, trustManager, keyCertChain, key, keyPassword, null,
            ciphers, cipherFilter, sessionCacheSize, sessionTimeout, clientAuth, startTls,
            sessionIdContext, useTasks, protocols, enableOcsp, apn, false, certificateCallback, privateKeyMethod,
            asyncPrivateKeyMethod, groups, maxCertificateList, tlsFalseStart, certCompressionConfig, credentials, tmpDhKeyLength)
    {
    }

    internal override ReferenceCountedOpenSslEngine NewEngine0(IByteBufAllocator alloc, string peerHost, int peerPort,
        bool jdkCompatibilityMode)
    {
        return new OpenSslEngine(this, alloc, peerHost, peerPort, jdkCompatibilityMode);
    }

    ~OpenSslServerContext()
    {
        ReleaseIfNeeded();
    }
}
