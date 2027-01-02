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

internal class ReferenceCountedOpenSslServerContext : ReferenceCountedOpenSslContext
{
    private static readonly bool EnableSessionCache =
        SystemPropertyUtil.GetBoolean("io.netty.handler.ssl.openssl.sessionCacheServer", true);
    private static readonly bool EnableSessionTicket =
        SystemPropertyUtil.GetBoolean("jdk.tls.server.enableSessionTicketExtension", false);
    private readonly OpenSslServerSessionContext _sessionContext;
    private readonly ClientAuth _clientAuth;

    internal ReferenceCountedOpenSslServerContext(X509Certificate2[] trustCertCollection = null,
        IX509TrustManager trustManager = null, X509Certificate2[] keyCertChain = null, object key = null,
        string keyPassword = null, IX509KeyManager keyManager = null, IEnumerable<string> ciphers = null,
        ICipherSuiteFilter cipherFilter = null, long sessionCacheSize = 0, long sessionTimeout = 0,
        ClientAuth clientAuth = ClientAuth.NONE, bool startTls = false,
        SessionIdContextBuilder sessionIdContext = null, bool? useTasks = null, string[] protocols = null,
        bool enableOcsp = false, ApplicationProtocolConfig apn = null, bool leakDetection = true,
        ICertificateCallback certificateCallback = null, IOpenSslPrivateKeyMethod privateKeyMethod = null,
        IOpenSslAsyncPrivateKeyMethod asyncPrivateKeyMethod = null, string[] groups = null,
        int? maxCertificateList = null, bool tlsFalseStart = false,
        OpenSslCertificateCompressionConfig certCompressionConfig = null,
        List<IOpenSslCredential> credentials = null, int? tmpDhKeyLength = null)
        : base(SSL.SSL_MODE_SERVER, ciphers, cipherFilter ?? IdentityCipherSuiteFilter.INSTANCE, startTls, leakDetection,
            useTasks, protocols, enableOcsp, apn, privateKeyMethod, asyncPrivateKeyMethod, groups,
            maxCertificateList, tlsFalseStart, certCompressionConfig, credentials, tmpDhKeyLength)
    {
        bool success = false;
        try
        {
            _clientAuth = clientAuth;
            _sessionContext = NewSessionContext(trustCertCollection, trustManager, keyCertChain, key,
                keyPassword, keyManager, sessionCacheSize, sessionTimeout, sessionIdContext, certificateCallback);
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

    internal ClientAuth ClientAuthMode => _clientAuth;

    internal override SSL.Connection NewConnection(string peerHost = null, int peerPort = -1)
    {
        var ssl = base.NewConnection(peerHost, peerPort);
        try
        {
            // ReferenceCountedOpenSslEngine applies client auth per connection.
            int level = _clientAuth switch
            {
                ClientAuth.NONE => SSL.SSL_CVERIFY_NONE,
                ClientAuth.OPTIONAL => SSL.SSL_CVERIFY_OPTIONAL,
                ClientAuth.REQUIRE => SSL.SSL_CVERIFY_REQUIRED,
                _ => throw new ArgumentOutOfRangeException(nameof(_clientAuth))
            };
            SSL.SetVerify(ssl, level, VerifyDepth);
            return ssl;
        }
        catch
        {
            ssl.Dispose();
            throw;
        }
    }

    internal override OpenSslServerSessionContext SessionContext()
    {
        return _sessionContext;
    }

    private OpenSslServerSessionContext NewSessionContext(X509Certificate2[] trustCertCollection,
        IX509TrustManager trustManager, X509Certificate2[] keyCertChain, object key, string keyPassword,
        IX509KeyManager keyManager, long sessionCacheSize, long sessionTimeout, SessionIdContextBuilder sessionIdContext,
        ICertificateCallback certificateCallback)
    {
        OpenSslKeyMaterialProvider provider = null;
        try
        {
            try
            {
                SSLContext.SetVerify(Ctx, SSL.SSL_CVERIFY_NONE, VerifyDepth);
                if (sessionIdContext == null)
                {
                    sessionIdContext = SslContextBuilder.NewSessionIdContextBuilder(_clientAuth);
                    if (keyManager != null)
                    {
                        sessionIdContext.SetKeyManager(keyManager);
                    }
                    else
                    {
                        sessionIdContext.SetKeyCertificateChain(keyCertChain);
                    }

                    if (trustCertCollection != null)
                    {
                        sessionIdContext.SetTrustedCertificates(trustCertCollection);
                    }
                    else
                    {
                        sessionIdContext.SetTrustManager(trustManager);
                    }
                }

                var factory = (certificateCallback as OpenSslKeyManager)?.OpenSslFactory;
                if (certificateCallback != null && factory is not OpenSslX509KeyManagerFactory && factory?.Factory == null)
                {
                    SSLContext.SetCertificateCallback(Ctx, certificateCallback);
                }
                else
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

            try
            {
                var manager = ChooseTrustManager(trustCertCollection, trustManager, null);
                SetVerifyCallback(Ctx, manager);
            }
            catch (Exception cause)
            {
                throw new AuthenticationException("unable to setup trustmanager", cause);
            }

            SSLContext.SetSniHostnameMatcher(Ctx, static (connection, hostname) =>
                connection.ExtendedSession?.Engine.CheckSniHostnameMatch(hostname) ?? true);

            var context = new OpenSslServerSessionContext(this, provider);
            // Do not enable resumption unless the session is scoped to this configuration.
            if (!context.SetSessionIdContext(sessionIdContext.Build()))
            {
                throw new AuthenticationException("failed to set session id context: " + SSL.GetLastError());
            }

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
