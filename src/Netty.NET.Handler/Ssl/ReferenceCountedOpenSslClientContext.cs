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
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal class ReferenceCountedOpenSslClientContext : ReferenceCountedOpenSslContext
{
    private static readonly bool EnableSessionCache =
        SystemPropertyUtil.GetBoolean("io.netty.handler.ssl.openssl.sessionCacheClient", true);
    private static readonly bool EnableSessionTicket =
        SystemPropertyUtil.GetBoolean("jdk.tls.client.enableSessionTicketExtension", false);
    private readonly OpenSslClientSessionContext _sessionContext;

    internal ReferenceCountedOpenSslClientContext(X509Certificate2[] trustCertCollection = null,
        IX509TrustManager trustManager = null, X509Certificate2[] keyCertChain = null, object key = null,
        string keyPassword = null, IX509KeyManager keyManager = null, IEnumerable<string> ciphers = null,
        ICipherSuiteFilter cipherFilter = null, long sessionCacheSize = 0, long sessionTimeout = 0,
        string targetHost = null, bool? useTasks = null, string[] protocols = null,
        bool enableOcsp = false, ApplicationProtocolConfig apn = null, bool leakDetection = true,
        bool startTls = false,
        ICertificateCallback certificateCallback = null, IOpenSslPrivateKeyMethod privateKeyMethod = null,
        IOpenSslAsyncPrivateKeyMethod asyncPrivateKeyMethod = null, string[] groups = null,
        int? maxCertificateList = null, bool tlsFalseStart = false,
        OpenSslCertificateCompressionConfig certCompressionConfig = null,
        List<IOpenSslCredential> credentials = null, int? tmpDhKeyLength = null)
        : base(SSL.SSL_MODE_CLIENT, ciphers, cipherFilter ?? IdentityCipherSuiteFilter.INSTANCE, startTls, leakDetection,
            useTasks, protocols, enableOcsp, apn, privateKeyMethod, asyncPrivateKeyMethod, groups,
            maxCertificateList, tlsFalseStart, certCompressionConfig, credentials, tmpDhKeyLength)
    {
        bool success = false;
        try
        {
            _sessionContext = NewSessionContext(trustCertCollection, trustManager, keyCertChain, key,
                keyPassword, keyManager, sessionCacheSize, sessionTimeout, targetHost, certificateCallback);
            if (EnableSessionTicket)
            {
                _sessionContext.SetTicketKeys();
            }

            success = true;
        }
        finally
        {
            if (!success)
            {
                Release();
            }
        }
    }

    internal IList<string> ServerNames { get; init; }

    internal string EndpointIdentificationAlgorithm { get; init; } = defaultEndpointVerificationAlgorithm;

    internal override OpenSslClientSessionContext SessionContext()
    {
        return _sessionContext;
    }

    private OpenSslClientSessionContext NewSessionContext(X509Certificate2[] trustCertCollection,
        IX509TrustManager trustManager, X509Certificate2[] keyCertChain, object key, string keyPassword,
        IX509KeyManager keyManager, long sessionCacheSize, long sessionTimeout, string targetHost,
        ICertificateCallback certificateCallback)
    {
        if ((key == null) != (keyCertChain == null))
        {
            throw new ArgumentException("Either both keyCertChain and key need to be null or neither of them");
        }

        OpenSslKeyMaterialProvider provider = null;
        try
        {
            try
            {
                var factory = (certificateCallback as OpenSslKeyManager)?.OpenSslFactory;
                if (certificateCallback != null && factory is not OpenSslX509KeyManagerFactory && factory?.Factory == null)
                {
                    SSLContext.SetCertificateCallback(Ctx, certificateCallback);
                }
                else if (factory != null || keyManager != null || keyCertChain != null)
                {
                    if (factory == null && keyManager == null)
                    {
                        factory = CertChainToKeyManagerFactory(keyCertChain, key, keyPassword);
                    }

                    provider = ProviderFor(factory, keyManager, keyPassword);
                    SetCertificateCallback(Ctx, provider, HasTmpDhKeys);
                }
            }
            catch (Exception cause)
            {
                throw new AuthenticationException("failed to set certificate and key", cause);
            }

            // SSL_VERIFY_PEER ensures trust failures send the correct alert (netty/netty#8942).
            SSLContext.SetVerify(Ctx, SSL.SSL_CVERIFY_OPTIONAL, VerifyDepth);
            try
            {
                var manager = ChooseTrustManager(trustCertCollection, trustManager, targetHost);
                if (!string.IsNullOrEmpty(targetHost) && manager is not IX509ExtendedTrustManager)
                {
                    throw new NotSupportedException("Endpoint identification requires an extended trust manager.");
                }

                SetVerifyCallback(Ctx, manager);
            }
            catch (Exception cause)
            {
                throw new AuthenticationException("unable to setup trustmanager", cause);
            }

            var context = new OpenSslClientSessionContext(this, provider);
            context.SetSessionCacheEnabled(EnableSessionCache);
            if (sessionCacheSize > 0)
            {
                context.SetSessionCacheSize((int)Math.Min(sessionCacheSize, int.MaxValue));
            }

            if (sessionTimeout > 0)
            {
                context.SetSessionTimeout((int)Math.Min(sessionTimeout, int.MaxValue));
            }

            provider = null;
            return context;
        }
        finally
        {
            provider?.Destroy();
        }
    }
}
