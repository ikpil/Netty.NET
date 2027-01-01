/*
 * Copyright 2015 The Netty Project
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
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Ssl;

/**
 * Builder for configuring a new SslContext for creation.
 */
// A callback is kept in its own field next to the factory field (the JCA
// TrustManagerFactoryWrapper/KeyManagerFactoryWrapper that wrap them are jvm-only-replaced) and setting either clears
// the other, as setting a factory clears the certificates. SNIServerName is the host name string: only SNIHostName is
// supported, and SslStream sends the SslClientAuthenticationOptions.TargetHost as the SNI name.
public sealed class SslContextBuilder
{

    /**
     * Creates a builder for new client-side {@link SslContext}.
     */
    public static SslContextBuilder ForClient()
    {
        return new SslContextBuilder(false);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param keyCertChainFile an X.509 certificate chain file in PEM format
     * @param keyFile a PKCS#8 private key file in PEM format
     * @see #keyManager(File, File)
     */
    public static SslContextBuilder ForServer(FileInfo keyCertChainFile, FileInfo keyFile)
    {
        return new SslContextBuilder(true).KeyManager(keyCertChainFile, keyFile);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param keyCertChainInputStream   an input stream for an X.509 certificate chain in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyInputStream            an input stream for a PKCS#8 private key in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     *
     * @see #keyManager(InputStream, InputStream)
     */
    public static SslContextBuilder ForServer(IOStream keyCertChainInputStream, IOStream keyInputStream)
    {
        return new SslContextBuilder(true).KeyManager(keyCertChainInputStream, keyInputStream);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain the X.509 certificate chain
     * @see #keyManager(PrivateKey, X509Certificate[])
     */
    public static SslContextBuilder ForServer(AsymmetricAlgorithm key, params X509Certificate2[] keyCertChain)
    {
        return new SslContextBuilder(true).KeyManager(key, keyCertChain);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain the X.509 certificate chain
     * @see #keyManager(PrivateKey, X509Certificate[])
     */
    public static SslContextBuilder ForServer(AsymmetricAlgorithm key, IEnumerable<X509Certificate2> keyCertChain)
    {
        return ForServer(key, ToArray(keyCertChain));
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param keyCertChainFile an X.509 certificate chain file in PEM format
     * @param keyFile a PKCS#8 private key file in PEM format
     * @param keyPassword the password of the {@code keyFile}, or {@code null} if it's not
     *     password-protected
     * @see #keyManager(File, File, String)
     */
    public static SslContextBuilder ForServer(
            FileInfo keyCertChainFile, FileInfo keyFile, string keyPassword)
    {
        return new SslContextBuilder(true).KeyManager(keyCertChainFile, keyFile, keyPassword);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param keyCertChainInputStream   an input stream for an X.509 certificate chain in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyInputStream            an input stream for a PKCS#8 private key in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyPassword the password of the {@code keyFile}, or {@code null} if it's not
     *     password-protected
     * @see #keyManager(InputStream, InputStream, String)
     */
    public static SslContextBuilder ForServer(
            IOStream keyCertChainInputStream, IOStream keyInputStream, string keyPassword)
    {
        return new SslContextBuilder(true).KeyManager(keyCertChainInputStream, keyInputStream, keyPassword);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain the X.509 certificate chain
     * @param keyPassword the password of the {@code keyFile}, or {@code null} if it's not
     *     password-protected
     * @see #keyManager(File, File, String)
     */
    public static SslContextBuilder ForServer(
            AsymmetricAlgorithm key, string keyPassword, params X509Certificate2[] keyCertChain)
    {
        return new SslContextBuilder(true).KeyManager(key, keyPassword, keyCertChain);
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain the X.509 certificate chain
     * @param keyPassword the password of the {@code keyFile}, or {@code null} if it's not
     *     password-protected
     * @see #keyManager(File, File, String)
     */
    public static SslContextBuilder ForServer(
            AsymmetricAlgorithm key, string keyPassword, IEnumerable<X509Certificate2> keyCertChain)
    {
        return ForServer(key, keyPassword, ToArray(keyCertChain));
    }

    /**
     * Creates a builder for new server-side {@link SslContext}.
     * <p>
     * If you use {@link SslProvider#OPENSSL} or {@link SslProvider#OPENSSL_REFCNT} consider using
     * {@link OpenSslX509KeyManagerFactory} or {@link OpenSslCachingX509KeyManagerFactory}.
     *
     * @param keyManagerFactory non-{@code null} factory for server's private key
     * @see #keyManager(KeyManagerFactory)
     */
    public static SslContextBuilder ForServer(SslStreamCertificateContext keyManagerFactory)
    {
        return new SslContextBuilder(true).KeyManager(keyManagerFactory);
    }

    public static SslContextBuilder ForServer(OpenSslX509KeyManagerFactory keyManagerFactory)
    {
        return new SslContextBuilder(true).KeyManager(keyManagerFactory);
    }

    public static SslContextBuilder ForServer(OpenSslCachingX509KeyManagerFactory keyManagerFactory)
    {
        return new SslContextBuilder(true).KeyManager(keyManagerFactory);
    }

    /**
     * Creates a builder for new server-side {@link SslContext} with {@link KeyManager}.
     *
     * @param keyManager non-{@code null} KeyManager for server's private key
     */
    public static SslContextBuilder ForServer(ServerCertificateSelectionCallback keyManager)
    {
        return new SslContextBuilder(true).KeyManager(keyManager);
    }

    private readonly bool forServer;
    private SslProvider provider;
    private X509Certificate2[] trustCertCollection;
    private X509ChainPolicy trustManagerFactory;
    private RemoteCertificateValidationCallback trustManager;
    private X509Certificate2[] keyCertChain;
    private AsymmetricAlgorithm key;
    private string keyPassword;
    private SslStreamCertificateContext keyManagerFactory;
    private IOpenSslKeyManagerFactory openSslFactory;
    private List<IOpenSslCredential> credentials;
    private ServerCertificateSelectionCallback serverKeyManager;
    private LocalCertificateSelectionCallback clientKeyManager;
    private IEnumerable<string> ciphers;
    private ICipherSuiteFilter cipherFilter = IdentityCipherSuiteFilter.INSTANCE;
    private ApplicationProtocolConfig apn;
    private long sessionCacheSize;
    private long sessionTimeout;
    private ClientAuth clientAuth = global::Netty.NET.Handler.Ssl.ClientAuth.NONE;
    private string[] protocols;
    private bool startTls;
    private bool enableOcsp;
    private RandomNumberGenerator secureRandom;
    private string keyStoreType = "PKCS12";
    private string endpointIdentificationAlgorithm;
    private readonly Dictionary<SslContextOption, object> options = new Dictionary<SslContextOption, object>();
    private readonly List<string> serverNames;

    private readonly SessionIdContextBuilder _sessionIdContextBuilder =
        NewSessionIdContextBuilder(global::Netty.NET.Handler.Ssl.ClientAuth.NONE);

    internal static SessionIdContextBuilder NewSessionIdContextBuilder(ClientAuth auth)
    {
        return new SessionIdContextBuilder().SetSeed("netty-server-session-id-context-v1"u8.ToArray())
            .SetClientAuth(auth);
    }

    /// <summary>
    /// Adds a BoringSSL credential for OPENSSL or OPENSSL_REFCNT. Keep it alive until Build returns.
    /// The context retains its own reference during construction.
    /// </summary>
    public SslContextBuilder AddCredential(IOpenSslCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        credentials ??= new List<IOpenSslCredential>();
        credentials.Add(credential);
        return this;
    }

    /// <summary>
    /// Adds BoringSSL credentials in order. Keep them alive until Build returns.
    /// </summary>
    public SslContextBuilder AddCredentials(params IOpenSslCredential[] credentials)
    {
        ObjectUtil.DeepCheckNotNull(nameof(credentials), credentials);
        this.credentials ??= new List<IOpenSslCredential>(credentials.Length);
        this.credentials.AddRange(credentials);
        return this;
    }

    /// <summary>
    /// Adds BoringSSL credentials in order. Keep them alive until Build returns.
    /// </summary>
    public SslContextBuilder AddCredentials(IEnumerable<IOpenSslCredential> credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        // Validate before appending. An IEnumerable may only support a single pass.
        var validated = new List<IOpenSslCredential>();
        foreach (IOpenSslCredential credential in credentials)
        {
            ArgumentNullException.ThrowIfNull(credential);
            validated.Add(credential);
        }

        this.credentials ??= new List<IOpenSslCredential>();
        this.credentials.AddRange(validated);
        return this;
    }

    internal SessionIdContextBuilder SessionIdContextBuilder()
    {
        return _sessionIdContextBuilder;
    }

    private SslContextBuilder(bool forServer)
    {
        this.forServer = forServer;

        if (!forServer)
        {
            endpointIdentificationAlgorithm = SslContext.defaultEndpointVerificationAlgorithm;
        }

        serverNames = forServer ? null : new List<string>(2); // Only for clients.
    }

    /**
     * Configure a {@link SslContextOption}.
     */
    public SslContextBuilder Option<T>(SslContextOption<T> option, T value)
    {
        if (value == null)
        {
            options.Remove(option);
        }
        else
        {
            options[option] = value;
        }

        return this;
    }

    /**
     * The {@link SslContext} implementation to use. {@code null} uses the default one.
     */
    public SslContextBuilder SslProvider(SslProvider provider)
    {
        this.provider = provider;
        return this;
    }

    /**
     * Sets the {@link KeyStore} type that should be used. {@code null} uses the default one.
     */
    public SslContextBuilder KeyStoreType(string keyStoreType)
    {
        this.keyStoreType = keyStoreType;
        return this;
    }

    /**
     * Trusted certificates for verifying the remote endpoint's certificate. The file should
     * contain an X.509 certificate collection in PEM format. {@code null} uses the system default.
     */
    public SslContextBuilder TrustManager(FileInfo trustCertCollectionFile)
    {
        try
        {
            return TrustManager(SslContext.ToX509Certificates(trustCertCollectionFile));
        }
        catch (Exception e)
        {
            throw new ArgumentException("File does not contain valid certificates: "
                    + trustCertCollectionFile, e);
        }
    }

    /**
     * Trusted certificates for verifying the remote endpoint's certificate. The input stream should
     * contain an X.509 certificate collection in PEM format. {@code null} uses the system default.
     * <p>
     * The caller is responsible for calling {@link InputStream#close()} after {@link #build()} has been called.
     */
    public SslContextBuilder TrustManager(IOStream trustCertCollectionInputStream)
    {
        try
        {
            return TrustManager(SslContext.ToX509Certificates(trustCertCollectionInputStream));
        }
        catch (Exception e)
        {
            throw new ArgumentException("Input stream does not contain valid certificates.", e);
        }
    }

    /**
     * Trusted certificates for verifying the remote endpoint's certificate, {@code null} uses the system default.
     */
    public SslContextBuilder TrustManager(params X509Certificate2[] trustCertCollection)
    {
        this.trustCertCollection = trustCertCollection != null ? (X509Certificate2[]) trustCertCollection.Clone() : null;
        _sessionIdContextBuilder.SetTrustedCertificates(this.trustCertCollection);
        trustManagerFactory = null;
        trustManager = null;
        return this;
    }

    /**
     * Trusted certificates for verifying the remote endpoint's certificate, {@code null} uses the system default.
     */
    public SslContextBuilder TrustManager(IEnumerable<X509Certificate2> trustCertCollection)
    {
        return TrustManager(ToArray(trustCertCollection));
    }

    /**
     * Trusted manager for verifying the remote endpoint's certificate. {@code null} uses the system default.
     */
    public SslContextBuilder TrustManager(X509ChainPolicy trustManagerFactory)
    {
        trustCertCollection = null;
        this.trustManagerFactory = trustManagerFactory;
        _sessionIdContextBuilder.SetTrustManagerFactory(trustManagerFactory);
        trustManager = null;
        return this;
    }

    /**
     * A single trusted manager for verifying the remote endpoint's certificate.
     * This is helpful when custom implementation of {@link TrustManager} is needed.
     * Internally, a simple wrapper of {@link TrustManagerFactory} that only produces this
     * specified {@link TrustManager} will be created, thus all the requirements specified in
     * {@link #trustManager(TrustManagerFactory trustManagerFactory)} also apply here.
     */
    // CLR: the TrustManagerFactoryWrapper (jvm-only-replaced) is not needed: the callback is kept as it is (see the
    // class comment). The callback receives SslStream's verdict as SslPolicyErrors, with RemoteCertificateNameMismatch
    // cleared when endpoint identification is disabled, and decides like an X509ExtendedTrustManager.
    public SslContextBuilder TrustManager(RemoteCertificateValidationCallback trustManager)
    {
        trustManagerFactory = null;
        this.trustManager = trustManager;
        _sessionIdContextBuilder.SetTrustManager(trustManager);
        trustCertCollection = null;
        return this;
    }

    /**
     * Identifying certificate for this host. {@code keyCertChainFile} and {@code keyFile} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param keyCertChainFile an X.509 certificate chain file in PEM format
     * @param keyFile a PKCS#8 private key file in PEM format
     */
    public SslContextBuilder KeyManager(FileInfo keyCertChainFile, FileInfo keyFile)
    {
        return KeyManager(keyCertChainFile, keyFile, null);
    }

    /**
     * Identifying certificate for this host. {@code keyCertChainInputStream} and {@code keyInputStream} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param keyCertChainInputStream   an input stream for an X.509 certificate chain in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyInputStream            an input stream for a PKCS#8 private key in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     */
    public SslContextBuilder KeyManager(IOStream keyCertChainInputStream, IOStream keyInputStream)
    {
        return KeyManager(keyCertChainInputStream, keyInputStream, null);
    }

    /**
     * Identifying certificate for this host. {@code keyCertChain} and {@code key} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain an X.509 certificate chain
     */
    public SslContextBuilder KeyManager(AsymmetricAlgorithm key, params X509Certificate2[] keyCertChain)
    {
        return KeyManager(key, null, keyCertChain);
    }

    /**
     * Identifying certificate for this host. {@code keyCertChain} and {@code key} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param key a PKCS#8 private key
     * @param keyCertChain an X.509 certificate chain
     */
    public SslContextBuilder KeyManager(AsymmetricAlgorithm key, IEnumerable<X509Certificate2> keyCertChain)
    {
        return KeyManager(key, ToArray(keyCertChain));
    }

    /**
     * Identifying certificate for this host. {@code keyCertChainFile} and {@code keyFile} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param keyCertChainFile an X.509 certificate chain file in PEM format
     * @param keyFile a PKCS#8 private key file in PEM format
     * @param keyPassword the password of the {@code keyFile}, or {@code null} if it's not
     *     password-protected
     */
    public SslContextBuilder KeyManager(FileInfo keyCertChainFile, FileInfo keyFile, string keyPassword)
    {
        X509Certificate2[] keyCertChain;
        AsymmetricAlgorithm key;

        try
        {
            keyCertChain = SslContext.ToX509Certificates(keyCertChainFile);
        }
        catch (Exception e)
        {
            throw new ArgumentException("File does not contain valid certificates: " + keyCertChainFile, e);
        }

        try
        {
            key = SslContext.ToPrivateKey(keyFile, keyPassword);
        }
        catch (Exception e)
        {
            throw new ArgumentException("File does not contain valid private key: " + keyFile, e);
        }

        return KeyManager(key, keyPassword, keyCertChain);
    }

    /**
     * Identifying certificate for this host. {@code keyCertChainInputStream} and {@code keyInputStream} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param keyCertChainInputStream   an input stream for an X.509 certificate chain in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyInputStream            an input stream for a PKCS#8 private key in PEM format. The caller is
     *                                  responsible for calling {@link InputStream#close()} after {@link #build()}
     *                                  has been called.
     * @param keyPassword the password of the {@code keyInputStream}, or {@code null} if it's not
     *     password-protected
     */
    public SslContextBuilder KeyManager(IOStream keyCertChainInputStream, IOStream keyInputStream,
            string keyPassword)
    {
        X509Certificate2[] keyCertChain;
        AsymmetricAlgorithm key;

        try
        {
            keyCertChain = SslContext.ToX509Certificates(keyCertChainInputStream);
        }
        catch (Exception e)
        {
            throw new ArgumentException("Input stream not contain valid certificates.", e);
        }

        try
        {
            key = SslContext.ToPrivateKey(keyInputStream, keyPassword);
        }
        catch (Exception e)
        {
            throw new ArgumentException("Input stream does not contain valid private key.", e);
        }

        return KeyManager(key, keyPassword, keyCertChain);
    }

    /**
     * Identifying certificate for this host. {@code keyCertChain} and {@code key} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param key a PKCS#8 private key file
     * @param keyPassword the password of the {@code key}, or {@code null} if it's not
     *     password-protected
     * @param keyCertChain an X.509 certificate chain
     */
    public SslContextBuilder KeyManager(AsymmetricAlgorithm key, string keyPassword,
            params X509Certificate2[] keyCertChain)
    {
        if (forServer)
        {
            ObjectUtil.CheckNonEmpty(keyCertChain, "keyCertChain");
            ObjectUtil.CheckNotNull(key, "key required for servers");
        }

        if (keyCertChain == null || keyCertChain.Length == 0)
        {
            this.keyCertChain = null;
        }
        else
        {
            foreach (X509Certificate2 cert in keyCertChain)
            {
                ObjectUtil.CheckNotNullWithIAE(cert, "cert");
            }

            this.keyCertChain = (X509Certificate2[]) keyCertChain.Clone();
        }

        this.key = key;
        _sessionIdContextBuilder.SetKeyCertificateChain(this.keyCertChain);
        this.keyPassword = keyPassword;
        openSslFactory = null;
        keyManagerFactory = null;
        serverKeyManager = null;
        clientKeyManager = null;
        return this;
    }

    /**
     * Identifying certificate for this host. {@code keyCertChain} and {@code key} may
     * be {@code null} for client contexts, which disables mutual authentication.
     *
     * @param key a PKCS#8 private key file
     * @param keyPassword the password of the {@code key}, or {@code null} if it's not
     *     password-protected
     * @param keyCertChain an X.509 certificate chain
     */
    public SslContextBuilder KeyManager(AsymmetricAlgorithm key, string keyPassword,
                                        IEnumerable<X509Certificate2> keyCertChain)
    {
        return KeyManager(key, keyPassword, ToArray(keyCertChain));
    }

    /**
     * Identifying manager for this host. {@code keyManagerFactory} may be {@code null} for
     * client contexts, which disables mutual authentication. Using a {@link KeyManagerFactory}
     * is only supported for {@link SslProvider#JDK} or {@link SslProvider#OPENSSL} / {@link SslProvider#OPENSSL_REFCNT}
     * if the used openssl version is 1.0.1+. You can check if your openssl version supports using a
     * {@link KeyManagerFactory} by calling {@link OpenSsl#supportsKeyManagerFactory()}. If this is not the case
     * you must use {@link #keyManager(File, File)} or {@link #keyManager(File, File, String)}.
     * <p>
     * If you use {@link SslProvider#OPENSSL} or {@link SslProvider#OPENSSL_REFCNT} consider using
     * {@link OpenSslX509KeyManagerFactory} or {@link OpenSslCachingX509KeyManagerFactory}.
     */
    public SslContextBuilder KeyManager(SslStreamCertificateContext keyManagerFactory)
    {
        if (forServer)
        {
            ObjectUtil.CheckNotNull(keyManagerFactory, "keyManagerFactory required for servers");
        }

        keyCertChain = null;
        key = null;
        keyPassword = null;
        serverKeyManager = null;
        clientKeyManager = null;
        openSslFactory = null;
        this.keyManagerFactory = keyManagerFactory;
        _sessionIdContextBuilder.SetKeyManagerFactory(keyManagerFactory);
        return this;
    }

    public SslContextBuilder KeyManager(OpenSslX509KeyManagerFactory keyManagerFactory)
    {
        if (keyManagerFactory == null)
        {
            return KeyManager((SslStreamCertificateContext)null);
        }

        this.keyManagerFactory = keyManagerFactory.Factory;
        keyCertChain = null;
        key = null;
        keyPassword = null;
        serverKeyManager = null;
        clientKeyManager = null;
        openSslFactory = keyManagerFactory;
        _sessionIdContextBuilder.SetKeyManagerFactory(keyManagerFactory);
        return this;
    }

    public SslContextBuilder KeyManager(OpenSslCachingX509KeyManagerFactory keyManagerFactory)
    {
        if (keyManagerFactory?.Server != null)
        {
            KeyManager(keyManagerFactory.Server);
        }
        else if (keyManagerFactory?.Client != null)
        {
            KeyManager(keyManagerFactory.Client);
        }
        else
        {
            KeyManager(keyManagerFactory?.Factory);
        }

        openSslFactory = keyManagerFactory;
        return this;
    }

    /**
     * A single key manager managing the identity information of this host.
     * This is helpful when custom implementation of {@link KeyManager} is needed.
     * Internally, a wrapper of {@link KeyManagerFactory} that only produces this specified
     * {@link KeyManager} will be created, thus all the requirements specified in
     * {@link #keyManager(KeyManagerFactory keyManagerFactory)} also apply here.
     */
    public SslContextBuilder KeyManager(ServerCertificateSelectionCallback keyManager)
    {
        if (forServer)
        {
            ObjectUtil.CheckNotNull(keyManager, "keyManager required for servers");
        }
        else if (keyManager != null)
        {
            throw new ArgumentException("keyManager of a client is a LocalCertificateSelectionCallback");
        }

        openSslFactory = null;
        keyManagerFactory = null;
        serverKeyManager = keyManager;
        _sessionIdContextBuilder.SetKeyManager(keyManager);
        clientKeyManager = null;
        keyCertChain = null;
        key = null;
        keyPassword = null;
        return this;
    }

    // A server builder requires a ServerCertificateSelectionCallback, as a server KeyManager must choose a server
    // alias, and a client builder rejects one.
    public SslContextBuilder KeyManager(LocalCertificateSelectionCallback keyManager)
    {
        if (forServer)
        {
            throw new ArgumentException("keyManager required for servers is a ServerCertificateSelectionCallback");
        }

        openSslFactory = null;
        keyManagerFactory = null;
        serverKeyManager = null;
        clientKeyManager = keyManager;
        _sessionIdContextBuilder.SetKeyManager(keyManager);
        keyCertChain = null;
        key = null;
        keyPassword = null;
        return this;
    }

    /**
     * The cipher suites to enable, in the order of preference. {@code null} to use default
     * cipher suites.
     */
    public SslContextBuilder Ciphers(IEnumerable<string> ciphers)
    {
        return Ciphers(ciphers, IdentityCipherSuiteFilter.INSTANCE);
    }

    /**
     * The cipher suites to enable, in the order of preference. {@code cipherFilter} will be
     * applied to the ciphers before use. If {@code ciphers} is {@code null}, then the default
     * cipher suites will be used.
     */
    // On Windows a context built with non-null ciphers therefore fails in newHandler (see JdkSslContext), while null
    // ciphers keep the operating system's choice.
    public SslContextBuilder Ciphers(IEnumerable<string> ciphers, ICipherSuiteFilter cipherFilter)
    {
        this.cipherFilter = ObjectUtil.CheckNotNull(cipherFilter, "cipherFilter");
        this.ciphers = ciphers;
        return this;
    }

    /**
     * Application protocol negotiation configuration. {@code null} disables support.
     */
    public SslContextBuilder ApplicationProtocolConfig(ApplicationProtocolConfig apn)
    {
        this.apn = apn;
        return this;
    }

    /**
     * Set the size of the cache used for storing SSL session objects. {@code 0} to use the
     * default value.
     */
    public SslContextBuilder SessionCacheSize(long sessionCacheSize)
    {
        this.sessionCacheSize = sessionCacheSize;
        return this;
    }

    /**
     * Set the timeout for the cached SSL session objects, in seconds. {@code 0} to use the
     * default value.
     */
    // CLR: kept for the API; SslStream has no session timeout setting (see SessionCacheSize).
    public SslContextBuilder SessionTimeout(long sessionTimeout)
    {
        this.sessionTimeout = sessionTimeout;
        return this;
    }

    /**
     * Sets the client authentication mode.
     */
    public SslContextBuilder ClientAuth(ClientAuth clientAuth)
    {
        this.clientAuth = clientAuth;
        _sessionIdContextBuilder.SetClientAuth(clientAuth);
        return this;
    }

    /**
     * The TLS protocol versions to enable.
     * @param protocols The protocols to enable, or {@code null} to enable the default protocols.
     * @see SSLEngine#setEnabledCipherSuites(String[])
     */
    public SslContextBuilder Protocols(params string[] protocols)
    {
        this.protocols = protocols == null ? null : (string[]) protocols.Clone();
        return this;
    }

    /**
     * The TLS protocol versions to enable.
     * @param protocols The protocols to enable, or {@code null} to enable the default protocols.
     * @see SSLEngine#setEnabledCipherSuites(String[])
     */
    public SslContextBuilder Protocols(IEnumerable<string> protocols)
    {
        return Protocols(ToArray(protocols));
    }

    /**
     * {@code true} if the first write request shouldn't be encrypted.
     */
    public SslContextBuilder StartTls(bool startTls)
    {
        this.startTls = startTls;
        return this;
    }

    /**
     * Enables OCSP stapling. Please note that not all {@link SslProvider} implementations support OCSP
     * stapling and an exception will be thrown upon {@link #build()}.
     *
     * @see OpenSsl#isOcspSupported()
     */
    [UnstableApi]
    public SslContextBuilder EnableOcsp(bool enableOcsp)
    {
        this.enableOcsp = enableOcsp;
        return this;
    }

    /**
     * Specify a non-default source of randomness for the {@link JdkSslContext}
     * <p>
     * In general, the best practice is to leave this unspecified, or to assign a new random source using the
     * default {@code new SecureRandom()} constructor.
     * Only assign this something when you have a good reason to.
     *
     * @param secureRandom the source of randomness for {@link JdkSslContext}
     *
     */
    public SslContextBuilder SecureRandom(RandomNumberGenerator secureRandom)
    {
        this.secureRandom = secureRandom;
        return this;
    }

    /**
     * Specify the endpoint identification algorithm (aka. hostname verification algorithm) that clients will use as
     * part of authenticating servers.
     * <p>
     * See <a href="https://docs.oracle.com/javase/8/docs/technotes/guides/security/StandardNames.html#jssenames">
     *     Java Security Standard Names</a> for a list of supported algorithms.
     *
     * @param algorithm either {@code "HTTPS"}, {@code "LDAPS"}, or {@code null} (disables hostname verification).
     * @see SSLParameters#setEndpointIdentificationAlgorithm(String)
     */
    public SslContextBuilder EndpointIdentificationAlgorithm(string algorithm)
    {
        endpointIdentificationAlgorithm = algorithm;
        return this;
    }

    /**
     * Add the given server name indication to this client context. This will cause the client to include a
     * Server Name Indication extension with its {@code ClientHello} message, as per
     * <a href="https://datatracker.ietf.org/doc/html/rfc6066#section-3">RFC 6066 section 3</a>.
     * <p>
     * Note that only one name per name type can be included in the message.
     * Currently, only the {@link SNIHostName} type is supported.
     * @param serverName The server name to include in the SNI extension.
     */
    public SslContextBuilder ServerName(string serverName)
    {
        if (forServer)
        {
            throw new NotSupportedException("Cannot add Server Name Indication extension, " +
                    "because this is a server context builder.");
        }
        ObjectUtil.CheckNotNull(serverName, "serverName");

        serverNames.Add(serverName);
        return this;
    }

    /**
     * Create new {@code SslContext} instance with configured settings.
     * <p>If {@link #sslProvider(SslProvider)} is set to {@link SslProvider#OPENSSL_REFCNT} then the caller is
     * responsible for releasing this object, or else native memory may leak.
     */
    public SslContext Build()
    {
        if (credentials != null)
        {
            _sessionIdContextBuilder.SetCredentials(credentials.ToArray());
        }

        if (forServer)
        {
            return SslContext.NewServerContextInternal(provider, trustCertCollection,
                trustManagerFactory, trustManager, keyCertChain, key, keyPassword, keyManagerFactory, serverKeyManager,
                ciphers, cipherFilter, apn, sessionCacheSize, sessionTimeout, clientAuth, protocols, startTls,
                enableOcsp, secureRandom, keyStoreType, options.ToArray(), _sessionIdContextBuilder, openSslFactory, credentials);
        }
        else
        {
            return SslContext.NewClientContextInternal(provider, trustCertCollection,
                trustManagerFactory, trustManager, keyCertChain, key, keyPassword, keyManagerFactory, clientKeyManager,
                ciphers, cipherFilter, apn, protocols, sessionCacheSize,
                sessionTimeout, startTls, enableOcsp, secureRandom, keyStoreType, endpointIdentificationAlgorithm,
                serverNames, options.ToArray(), openSslFactory, credentials);
        }
    }

    private static T[] ToArray<T>(IEnumerable<T> iterable)
    {
        if (iterable == null)
        {
            return null;
        }

        List<T> list = new List<T>();

        foreach (T element in iterable)
        {
            list.Add(element);
        }

        return list.ToArray();
    }
}
