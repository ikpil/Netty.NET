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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Ssl;

/**
 * A secure socket protocol implementation which acts as a factory for {@link SSLEngine} and {@link SslHandler}.
 * Internally, it is implemented via JDK's {@link SSLContext} or OpenSSL's {@code SSL_CTX}.
 *
 * <h3>Making your server support SSL/TLS</h3>
 * <pre>
 * // In your {@link ChannelInitializer}:
 * {@link ChannelPipeline} p = channel.pipeline();
 * {@link SslContext} sslCtx = {@link SslContextBuilder#forServer(File, File) SslContextBuilder.forServer(...)}.build();
 * p.addLast("ssl", {@link #newHandler(ByteBufAllocator) sslCtx.newHandler(channel.alloc())});
 * ...
 * </pre>
 *
 * <h3>Making your client support SSL/TLS</h3>
 * <pre>
 * // In your {@link ChannelInitializer}:
 * {@link ChannelPipeline} p = channel.pipeline();
 * {@link SslContext} sslCtx = {@link SslContextBuilder#forClient() SslContextBuilder.forClient()}.build();
 * p.addLast("ssl", {@link #newHandler(ByteBufAllocator, String, int) sslCtx.newHandler(channel.alloc(), host, port)});
 * ...
 * </pre>
 */
public abstract class SslContext
{
    private static readonly IInternalLogger logger = InternalLoggerFactory.GetInstance(typeof(SslContext));

    private const string DEFAULT_ENDPOINT_VERIFICATION_ALGORITHM_PROPERTY =
            "io.netty.handler.ssl.defaultEndpointVerificationAlgorithm";

    /**
     * Endpoint verification is enabled by default from Netty 4.2 onward, but it wasn't in Netty 4.1 and earlier.
     * The {@value #DEFAULT_ENDPOINT_VERIFICATION_ALGORITHM_PROPERTY} can be set to one of the following
     * values to control this behavior:
     * <ul>
     *     <li>{@code "HTTPS"} — verify subject by DNS hostnames; this is the Netty 4.2 default.</li>
     *     <li>{@code "LDAP"} — verify subject by LDAP identity.</li>
     *     <li>{@code "NONE"} — don't enable endpoint verification by default; this is the Netty 4.1 behavior.</li>
     * </ul>
     */
    protected internal static readonly string defaultEndpointVerificationAlgorithm;

    static SslContext()
    {
        string defaultEndpointVerification = SystemPropertyUtil.Get(DEFAULT_ENDPOINT_VERIFICATION_ALGORITHM_PROPERTY);
        if ("LDAP".Equals(defaultEndpointVerification, StringComparison.OrdinalIgnoreCase))
        {
            defaultEndpointVerificationAlgorithm = "LDAP";
        }
        else if ("NONE".Equals(defaultEndpointVerification, StringComparison.OrdinalIgnoreCase))
        {
            logger.Info("Default SSL endpoint verification has been disabled:  -D{}=\"{}\"",
                    DEFAULT_ENDPOINT_VERIFICATION_ALGORITHM_PROPERTY, defaultEndpointVerification);
            defaultEndpointVerificationAlgorithm = null;
        }
        else
        {
            if (defaultEndpointVerification != null &&
                !"HTTPS".Equals(defaultEndpointVerification, StringComparison.OrdinalIgnoreCase))
            {
                logger.Warn("Unknown default SSL endpoint verification algorithm: -D{}=\"{}\", " +
                                "will use \"HTTPS\" instead.",
                        DEFAULT_ENDPOINT_VERIFICATION_ALGORITHM_PROPERTY, defaultEndpointVerification);
            }

            defaultEndpointVerificationAlgorithm = "HTTPS";
        }
    }

    private readonly bool startTls;
    private readonly IAttributeMap attributes = new DefaultAttributeMap();

    /**
     * Returns the default server-side implementation provider currently in use.
     *
     * @return {@link SslProvider#OPENSSL} if OpenSSL is available. {@link SslProvider#JDK} otherwise.
     */
    public static SslProvider DefaultServerProvider()
    {
        return DefaultProvider();
    }

    /**
     * Returns the default client-side implementation provider currently in use.
     *
     * @return {@link SslProvider#OPENSSL} if OpenSSL is available. {@link SslProvider#JDK} otherwise.
     */
    public static SslProvider DefaultClientProvider()
    {
        return DefaultProvider();
    }

    private static IX509TrustManager NewOpenSslTrustManager(X509ChainPolicy policy,
        RemoteCertificateValidationCallback callback)
    {
        return policy == null && callback == null
            ? null
            : new OpenSslX509TrustManager(policy ?? new X509ChainPolicy(), callback, null);
    }

    private static (bool?, IOpenSslPrivateKeyMethod, IOpenSslAsyncPrivateKeyMethod, string[], int?, bool,
        OpenSslCertificateCompressionConfig, int?) OpenSslOptions(
        KeyValuePair<SslContextOption, object>[] options)
    {
        OpenSslCertificateCompressionConfig certCompressionConfig = null;
        bool tlsFalseStart = false;
        bool? useTasks = null;
        IOpenSslPrivateKeyMethod method = null;
        IOpenSslAsyncPrivateKeyMethod asyncMethod = null;
        string[] groups = null;
        int? tmpDhKeyLength = null;
        int? maxCertificateList = null;
        if (options != null)
        {
            foreach (var option in options)
            {
                if (option.Key == OpenSslContextOption.TLS_FALSE_START)
                {
                    tlsFalseStart = (bool)option.Value;
                }
                else if (option.Key == OpenSslContextOption.USE_TASKS)
                {
                    useTasks = (bool)option.Value;
                }
                else if (option.Key == OpenSslContextOption.PRIVATE_KEY_METHOD)
                {
                    method = (IOpenSslPrivateKeyMethod)option.Value;
                }
                else if (option.Key == OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD)
                {
                    asyncMethod = (IOpenSslAsyncPrivateKeyMethod)option.Value;
                }
                else if (option.Key == OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS)
                {
                    certCompressionConfig = (OpenSslCertificateCompressionConfig)option.Value;
                }
                else if (option.Key == OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES)
                {
                    maxCertificateList = (int)option.Value;
                }
                else if (option.Key == OpenSslContextOption.TMP_DH_KEYLENGTH)
                {
                    tmpDhKeyLength = (int)option.Value;
                }
                else if (option.Key == OpenSslContextOption.GROUPS)
                {
                    groups = (string[])option.Value;
                }
            }
        }

        return (useTasks, method, asyncMethod, groups, maxCertificateList, tlsFalseStart, certCompressionConfig, tmpDhKeyLength);
    }

    private static SslProvider DefaultProvider()
    {
        return OpenSsl.IsAvailable() ? SslProvider.OPENSSL : SslProvider.JDK;
    }

    // CLR: the JCA java.security.Provider (sslContextProvider) is not taken (no counterpart), the OpenSslCredential list
    // is library-not-ported, and the trust and key material take their BCL types (see the class comment), with the
    // TrustManager/KeyManager callbacks next to the factories. The JDK case builds what the @Deprecated
    // JdkSslServerContext constructor built (JdkSslContext.NewJdkSslServerContext).
    internal static SslContext NewServerContextInternal(
            SslProvider provider,
            X509Certificate2[] trustCertCollection, X509ChainPolicy trustManagerFactory,
            RemoteCertificateValidationCallback trustManager,
            X509Certificate2[] keyCertChain, AsymmetricAlgorithm key, string keyPassword,
            SslStreamCertificateContext keyManagerFactory, ServerCertificateSelectionCallback keyManager,
            IEnumerable<string> ciphers, ICipherSuiteFilter cipherFilter, ApplicationProtocolConfig apn,
            long sessionCacheSize, long sessionTimeout, ClientAuth clientAuth, string[] protocols, bool startTls,
            bool enableOcsp, RandomNumberGenerator secureRandom, string keyStoreType,
            KeyValuePair<SslContextOption, object>[] ctxOptions, SessionIdContextBuilder sessionIdContext = null,
            IOpenSslKeyManagerFactory openSslFactory = null, List<IOpenSslCredential> credentials = null)
    {

        if (provider == null)
        {
            provider = DefaultServerProvider();
        }

        if (provider == SslProvider.JDK)
        {
            if (openSslFactory is OpenSslX509KeyManagerFactory { Factory: null })
            {
                throw new NotSupportedException("This key store requires an OpenSSL provider.");
            }

            if (enableOcsp)
            {
                throw new ArgumentException("OCSP is not supported with this SslProvider: " + provider);
            }

            if (credentials is { Count: > 0 })
            {
                throw new ArgumentException("OpenSslCredential is not supported with SslProvider.JDK. " +
                    "Use SslProvider.OPENSSL or SslProvider.OPENSSL_REFCNT instead.");
            }

            return JdkSslContext.NewJdkSslServerContext(
                    trustCertCollection, trustManagerFactory, trustManager, keyCertChain, key, keyPassword,
                    keyManagerFactory, keyManager, ciphers, cipherFilter, apn, sessionCacheSize, sessionTimeout,
                    clientAuth, protocols, startTls, secureRandom, keyStoreType);
        }

        if (provider == SslProvider.OPENSSL || provider == SslProvider.OPENSSL_REFCNT)
        {
            OpenSsl.EnsureAvailability();
            var trust = NewOpenSslTrustManager(trustManagerFactory, trustManager);
            var keys = OpenSslKeyManager.Create(keyManagerFactory, keyManager, null, openSslFactory);
            var (useTasks, privateKeyMethod, asyncPrivateKeyMethod, groups, maxCertificateList, tlsFalseStart, certCompressionConfig, tmpDhKeyLength) =
                OpenSslOptions(ctxOptions);
            if (provider == SslProvider.OPENSSL)
            {
                return new OpenSslServerContext(trustCertCollection, trust, keyCertChain, key, keyPassword, keys,
                    ciphers, cipherFilter, sessionCacheSize, sessionTimeout, clientAuth, startTls,
                    sessionIdContext, useTasks, protocols, enableOcsp, apn, privateKeyMethod, asyncPrivateKeyMethod,
                    groups, maxCertificateList, tlsFalseStart, certCompressionConfig, credentials, tmpDhKeyLength);
            }

            return new ReferenceCountedOpenSslServerContext(trustCertCollection, trust, keyCertChain, key,
                keyPassword, null, ciphers, cipherFilter, sessionCacheSize, sessionTimeout, clientAuth,
                startTls, sessionIdContext, useTasks, protocols, enableOcsp, apn, certificateCallback: keys,
                privateKeyMethod: privateKeyMethod, asyncPrivateKeyMethod: asyncPrivateKeyMethod, groups: groups,
                maxCertificateList: maxCertificateList, tlsFalseStart: tlsFalseStart,
                certCompressionConfig: certCompressionConfig, credentials: credentials, tmpDhKeyLength: tmpDhKeyLength);
        }

        throw new UnreachableException("Unexpected provider: " + provider);
    }

    internal static SslContext NewClientContextInternal(
            SslProvider provider,
            X509Certificate2[] trustCert, X509ChainPolicy trustManagerFactory,
            RemoteCertificateValidationCallback trustManager,
            X509Certificate2[] keyCertChain, AsymmetricAlgorithm key, string keyPassword,
            SslStreamCertificateContext keyManagerFactory, LocalCertificateSelectionCallback keyManager,
            IEnumerable<string> ciphers, ICipherSuiteFilter cipherFilter, ApplicationProtocolConfig apn,
            string[] protocols, long sessionCacheSize, long sessionTimeout, bool enableOcsp,
            RandomNumberGenerator secureRandom, string keyStoreType, string endpointIdentificationAlgorithm,
            IList<string> serverNames,
            KeyValuePair<SslContextOption, object>[] options)
    {
        return NewClientContextInternal(provider, trustCert, trustManagerFactory, trustManager, keyCertChain, key,
                keyPassword, keyManagerFactory, keyManager, ciphers, cipherFilter, apn, protocols, sessionCacheSize,
                sessionTimeout, false, enableOcsp, secureRandom, keyStoreType, endpointIdentificationAlgorithm,
                serverNames, options);
    }

    // CLR: see NewServerContextInternal; the JDK case builds what the @Deprecated JdkSslClientContext constructor built
    // (JdkSslContext.NewJdkSslClientContext), which, as in the source, does not pass startTls on.
    internal static SslContext NewClientContextInternal(
            SslProvider provider,
            X509Certificate2[] trustCert, X509ChainPolicy trustManagerFactory,
            RemoteCertificateValidationCallback trustManager,
            X509Certificate2[] keyCertChain, AsymmetricAlgorithm key, string keyPassword,
            SslStreamCertificateContext keyManagerFactory, LocalCertificateSelectionCallback keyManager,
            IEnumerable<string> ciphers, ICipherSuiteFilter cipherFilter, ApplicationProtocolConfig apn,
            string[] protocols, long sessionCacheSize, long sessionTimeout, bool startTls, bool enableOcsp,
            RandomNumberGenerator secureRandom, string keyStoreType, string endpointIdentificationAlgorithm,
            IList<string> serverNames,
            KeyValuePair<SslContextOption, object>[] options,
            IOpenSslKeyManagerFactory openSslFactory = null, List<IOpenSslCredential> credentials = null)
    {
        if (provider == null)
        {
            provider = DefaultClientProvider();
        }

        if (provider == SslProvider.JDK)
        {
            if (openSslFactory is OpenSslX509KeyManagerFactory { Factory: null })
            {
                throw new NotSupportedException("This key store requires an OpenSSL provider.");
            }

            if (enableOcsp)
            {
                throw new ArgumentException("OCSP is not supported with this SslProvider: " + provider);
            }

            if (credentials is { Count: > 0 })
            {
                throw new ArgumentException("OpenSslCredential is not supported with SslProvider.JDK. " +
                    "Use SslProvider.OPENSSL or SslProvider.OPENSSL_REFCNT instead.");
            }

            return JdkSslContext.NewJdkSslClientContext(
                    trustCert, trustManagerFactory, trustManager, keyCertChain, key, keyPassword,
                    keyManagerFactory, keyManager, ciphers, cipherFilter, apn, protocols, sessionCacheSize,
                    sessionTimeout, secureRandom, keyStoreType, endpointIdentificationAlgorithm,
                    serverNames);
        }

        if (provider == SslProvider.OPENSSL || provider == SslProvider.OPENSSL_REFCNT)
        {
            OpenSsl.EnsureAvailability();
            var trust = NewOpenSslTrustManager(trustManagerFactory, trustManager);
            var keys = OpenSslKeyManager.Create(keyManagerFactory, null, keyManager, openSslFactory);
            var (useTasks, privateKeyMethod, asyncPrivateKeyMethod, groups, maxCertificateList, tlsFalseStart, certCompressionConfig, tmpDhKeyLength) =
                OpenSslOptions(options);
            if (provider == SslProvider.OPENSSL)
            {
                return new OpenSslClientContext(trustCert, trust, keyCertChain, key, keyPassword, keys,
                    ciphers, cipherFilter, sessionCacheSize, sessionTimeout, null, useTasks, protocols,
                    enableOcsp, apn, startTls, privateKeyMethod, asyncPrivateKeyMethod, groups,
                    maxCertificateList, tlsFalseStart, certCompressionConfig, credentials, tmpDhKeyLength)
                {
                    EndpointIdentificationAlgorithm = endpointIdentificationAlgorithm,
                    ServerNames = serverNames == null ? null : new List<string>(serverNames)
                };
            }

            return new ReferenceCountedOpenSslClientContext(trustCert, trust, keyCertChain, key, keyPassword,
                null, ciphers, cipherFilter, sessionCacheSize, sessionTimeout, null, useTasks, protocols,
                enableOcsp, apn, startTls: startTls, certificateCallback: keys,
                privateKeyMethod: privateKeyMethod, asyncPrivateKeyMethod: asyncPrivateKeyMethod, groups: groups,
                maxCertificateList: maxCertificateList, tlsFalseStart: tlsFalseStart,
                certCompressionConfig: certCompressionConfig, credentials: credentials, tmpDhKeyLength: tmpDhKeyLength)
            {
                EndpointIdentificationAlgorithm = endpointIdentificationAlgorithm,
                ServerNames = serverNames == null ? null : new List<string>(serverNames)
            };
        }

        throw new UnreachableException("Unexpected provider: " + provider);
    }

    /**
     * Creates a new instance (startTls set to {@code false}).
     */
    protected SslContext() : this(false)
    {
    }

    /**
     * Creates a new instance.
     */
    // CLR: the source delegates to the package-private SslContext(startTls, ResumptionController); the resumption
    // controller is not ported, so the field is set here.
    protected SslContext(bool startTls)
    {
        this.startTls = startTls;
    }

    /**
     * Returns the {@link AttributeMap} that belongs to this {@link SslContext} .
     */
    public IAttributeMap Attributes()
    {
        return attributes;
    }

    /**
     * Returns {@code true} if and only if this context is for server-side.
     */
    public bool IsServer()
    {
        return !IsClient();
    }

    /**
     * Returns the {@code true} if and only if this context is for client-side.
     */
    public abstract bool IsClient();

    /**
     * Returns the list of enabled cipher suites, in the order of preference.
     */
    public abstract IList<string> CipherSuites();

    /**
     * Returns the object responsible for negotiating application layer protocols for the TLS NPN/ALPN extensions.
     */
    public abstract IApplicationProtocolNegotiator ApplicationProtocolNegotiator();

    /**
     * Create a new SslHandler.
     * @see #newHandler(ByteBufAllocator, Executor)
     */
    public SslHandler NewHandler(IByteBufAllocator alloc)
    {
        return NewHandler(alloc, startTls);
    }

    /**
     * Create a new SslHandler.
     * @see #newHandler(ByteBufAllocator)
     */
    // Each provider constructs its engine and passes it to SslHandler.
    protected internal abstract SslHandler NewHandler(IByteBufAllocator alloc, bool startTls);

    public SslHandler NewHandler(IByteBufAllocator alloc, IExecutor delegatedTaskExecutor)
    {
        ArgumentNullException.ThrowIfNull(delegatedTaskExecutor);
        return NewHandler(alloc, startTls, delegatedTaskExecutor);
    }

    protected internal virtual SslHandler NewHandler(IByteBufAllocator alloc, bool startTls, IExecutor delegatedTaskExecutor)
    {
        // SslStream schedules its own asynchronous work.
        return NewHandler(alloc, startTls);
    }

    /**
     * Creates a new {@link SslHandler}
     *
     * @see #newHandler(ByteBufAllocator, String, int, Executor)
     */
    public SslHandler NewHandler(IByteBufAllocator alloc, string peerHost, int peerPort)
    {
        return NewHandler(alloc, peerHost, peerPort, startTls);
    }

    /**
     * Create a new SslHandler.
     * @see #newHandler(ByteBufAllocator, String, int, boolean, Executor)
     */
    protected internal abstract SslHandler NewHandler(IByteBufAllocator alloc, string peerHost, int peerPort,
                                                      bool startTls);

    /**
     * Generates a key specification for an (encrypted) private key.
     *
     * @param password characters, if {@code null} an unencrypted key is assumed
     * @param key bytes of the DER encoded private key
     *
     * @return a key specification
     *
     * @throws IOException if parsing {@code key} fails
     * @throws NoSuchAlgorithmException if the algorithm used to encrypt {@code key} is unknown
     * @throws NoSuchPaddingException if the padding scheme specified in the decryption algorithm is unknown
     * @throws InvalidKeySpecException if the decryption key based on {@code password} cannot be generated
     * @throws InvalidKeyException if the decryption key based on {@code password} cannot be used to decrypt
     *                             {@code key}
     * @throws InvalidAlgorithmParameterException if decryption algorithm parameters are somehow faulty
     */
    // @Deprecated without @deprecated text (no replacement named), so it is ported with [Obsolete].
    [Obsolete]
    protected internal static byte[] GenerateKeySpec(char[] password, byte[] key)
    {

        if (password == null)
        {
            return key;
        }

        CryptographicException failure = null;

        foreach (AsymmetricAlgorithm candidate in KeyCandidates())
        {
            using (candidate)
            {
                try
                {
                    candidate.ImportEncryptedPkcs8PrivateKey(password, key, out _);

                    return candidate.ExportPkcs8PrivateKey();
                }
                catch (CryptographicException e)
                {
                    failure = e;
                }
            }
        }

        throw failure;
    }

    private static IEnumerable<AsymmetricAlgorithm> KeyCandidates()
    {
        yield return RSA.Create();

        // Some .NET platforms lack a DSA provider. Still try EC after RSA rejects the key.
        DSA dsa = null;

        try
        {
            dsa = DSA.Create();
        }
        catch (PlatformNotSupportedException)
        {
        }

        if (dsa != null)
        {
            yield return dsa;
        }

        yield return ECDsa.Create();
    }

    /**
     * Generates a new {@link KeyStore}.
     *
     * @param certChain an X.509 certificate chain
     * @param key a PKCS#8 private key
     * @param keyPasswordChars the password of the {@code keyFile}.
     *                    {@code null} if it's not password-protected.
     * @param keyStoreType The KeyStore Type you want to use
     * @return generated {@link KeyStore}.
     */
    protected internal static byte[] BuildKeyStore(X509Certificate2[] certChain, AsymmetricAlgorithm key,
                                  char[] keyPasswordChars, string keyStoreType)
    {
        X509Certificate2Collection ks = new X509Certificate2Collection();
        ks.Add(CopyWithPrivateKey(X509CertificateLoader.LoadCertificate(certChain[0].RawData), key));

        for (int i = 1; i < certChain.Length; i++)
        {
            ks.Add(certChain[i]);
        }

        return ks.Export(X509ContentType.Pkcs12, keyPasswordChars == null ? null : new string(keyPasswordChars));
    }

    private static X509Certificate2 CopyWithPrivateKey(X509Certificate2 certificate, AsymmetricAlgorithm key)
    {
        switch (key)
        {
            case RSA rsa:
                return certificate.CopyWithPrivateKey(rsa);
            case DSA dsa:
                return certificate.CopyWithPrivateKey(dsa);
            case ECDsa ecdsa:
                return certificate.CopyWithPrivateKey(ecdsa);
            case ECDiffieHellman ecdh:
                return certificate.CopyWithPrivateKey(ecdh);
            default:
                throw new CryptographicException("Unsupported private key: " +
                        (key == null ? "null" : key.GetType().FullName));
        }
    }

    protected internal static AsymmetricAlgorithm ToPrivateKey(FileInfo keyFile, string keyPassword)
    {
        return ToPrivateKey(keyFile, keyPassword, true);
    }

    internal static AsymmetricAlgorithm ToPrivateKey(FileInfo keyFile, string keyPassword, bool tryBouncyCastle)
    {
        if (keyFile == null)
        {
            return null;
        }

        // try BC first, if this fail fallback to original key extraction process
        if (tryBouncyCastle)
        {
            AsymmetricAlgorithm pk = ReadPemPrivateKey(keyFile, keyPassword);
            if (pk != null)
            {
                return pk;
            }
        }

        return GetPrivateKeyFromByteBuffer(PemReader.ReadPrivateKey(keyFile), keyPassword);
    }

    // CLR: see ToPrivateKey(FileInfo, string, bool). markSupported/mark/reset are CanSeek and Position: a stream that
    // cannot seek is copied into a MemoryStream, the BufferedInputStream counterpart, which can return to any position.
    protected internal static AsymmetricAlgorithm ToPrivateKey(IOStream keyInputStream, string keyPassword)
    {
        if (keyInputStream == null)
        {
            return null;
        }

        // try BC first, if this fail fallback to original key extraction process
        if (!keyInputStream.CanSeek)
        {
            // We need an input stream that supports resetting, in case BouncyCastle fails to read.
            MemoryStream buffered = new MemoryStream();
            keyInputStream.CopyTo(buffered);
            buffered.Position = 0;
            keyInputStream = buffered;
        }

        long mark = keyInputStream.Position; // Be able to reset up to 1 MiB of data.
        AsymmetricAlgorithm pk = ReadPemPrivateKey(keyInputStream, keyPassword);
        if (pk != null)
        {
            return pk;
        }

        // BouncyCastle could not read the key. Reset the input stream in case the input position changed.
        keyInputStream.Position = mark;

        return GetPrivateKeyFromByteBuffer(PemReader.ReadPrivateKey(keyInputStream), keyPassword);
    }

    // CLR-only helper replacing BouncyCastlePemReader.getPrivateKey(File, String), which returns null when it cannot read
    // the key; see ReadPemPrivateKey(string, string).
    private static AsymmetricAlgorithm ReadPemPrivateKey(FileInfo keyFile, string keyPassword)
    {
        string pem;

        try
        {
            pem = File.ReadAllText(keyFile.FullName, Encoding.ASCII);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return null;
        }

        return ReadPemPrivateKey(pem, keyPassword);
    }

    // CLR-only helper replacing BouncyCastlePemReader.getPrivateKey(InputStream, String); see
    // ReadPemPrivateKey(string, string).
    private static AsymmetricAlgorithm ReadPemPrivateKey(IOStream keyInputStream, string keyPassword)
    {
        string pem;

        try
        {
            using (StreamReader reader = new StreamReader(keyInputStream, Encoding.ASCII, false, 4096, true))
            {
                pem = reader.ReadToEnd();
            }
        }
        catch (IOException)
        {
            return null;
        }

        return ReadPemPrivateKey(pem, keyPassword);
    }

    private static AsymmetricAlgorithm ReadPemPrivateKey(string pem, string keyPassword)
    {
        if (pem.IndexOf("PRIVATE KEY-----", StringComparison.Ordinal) < 0)
        {
            return null;
        }

        foreach (AsymmetricAlgorithm candidate in KeyCandidates())
        {
            try
            {
                if (keyPassword == null)
                {
                    candidate.ImportFromPem(pem);
                }
                else
                {
                    candidate.ImportFromEncryptedPem(pem, keyPassword);
                }

                return candidate;
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException)
            {
                candidate.Dispose();
            }
        }

        return null;
    }

    // CLR: KeyFactory.getInstance("RSA"/"DSA"/"EC").generatePrivate(PKCS8EncodedKeySpec) is ImportPkcs8PrivateKey
    // ("imports the public/private keypair from a PKCS#8 PrivateKeyInfo structure after decryption",
    // https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.asymmetricalgorithm.importpkcs8privatekey?view=net-10.0)
    // on RSA, DSA and ECDsa; InvalidKeySpecException is its CryptographicException.
    private static AsymmetricAlgorithm GetPrivateKeyFromByteBuffer(ByteBuf encodedKeyBuf, string keyPassword)
    {

        byte[] encodedKey = new byte[encodedKeyBuf.ReadableBytes()];
        encodedKeyBuf.ReadBytes(encodedKey).Release();

#pragma warning disable CS0612 // @Deprecated generateKeySpec is called by the source too.
        byte[] encodedKeySpec = GenerateKeySpec(
                keyPassword == null ? null : keyPassword.ToCharArray(), encodedKey);
#pragma warning restore CS0612
        CryptographicException failure = null;

        foreach (AsymmetricAlgorithm candidate in KeyCandidates())
        {
            try
            {
                candidate.ImportPkcs8PrivateKey(encodedKeySpec, out _);
                return candidate;
            }
            catch (CryptographicException e)
            {
                candidate.Dispose();
                failure = e;
            }
        }

        throw new CryptographicException("Neither RSA, DSA nor EC worked", failure);
    }

    /**
     * Build a {@link TrustManagerFactory} from a certificate chain file.
     * @param certChainFile The certificate file to build from.
     * @param trustManagerFactory The existing {@link TrustManagerFactory} that will be used if not {@code null}.
     * @return A {@link TrustManagerFactory} which contains the certificates in {@code certChainFile}
     */
    // @Deprecated without @deprecated text (no replacement named), so it is ported with [Obsolete].
    [Obsolete]
    protected internal static X509ChainPolicy BuildTrustManagerFactory(
            FileInfo certChainFile, X509ChainPolicy trustManagerFactory)
    {
        return BuildTrustManagerFactory(certChainFile, trustManagerFactory, null);
    }

    /**
     * Build a {@link TrustManagerFactory} from a certificate chain file.
     * @param certChainFile The certificate file to build from.
     * @param trustManagerFactory The existing {@link TrustManagerFactory} that will be used if not {@code null}.
     * @param keyType The KeyStore Type you want to use
     * @return A {@link TrustManagerFactory} which contains the certificates in {@code certChainFile}
     */
    protected internal static X509ChainPolicy BuildTrustManagerFactory(
            FileInfo certChainFile, X509ChainPolicy trustManagerFactory, string keyType)
    {
        X509Certificate2[] x509Certs = ToX509Certificates(certChainFile);

        return BuildTrustManagerFactory(x509Certs, trustManagerFactory, keyType);
    }

    protected internal static X509Certificate2[] ToX509Certificates(FileInfo file)
    {
        if (file == null)
        {
            return null;
        }

        return GetCertificatesFromBuffers(PemReader.ReadCertificates(file));
    }

    protected internal static X509Certificate2[] ToX509Certificates(IOStream @in)
    {
        if (@in == null)
        {
            return null;
        }

        return GetCertificatesFromBuffers(PemReader.ReadCertificates(@in));
    }

    // CLR: CertificateFactory.generateCertificate is X509CertificateLoader.LoadCertificate, which throws
    // CryptographicException (CertificateException) for data that is not a certificate
    // (src/Netty.NET.Handler/Ssl/Util/LazyX509Certificate.cs uses it the same way); the DER bytes are read through the
    // ByteBufInputStream as in the source. RuntimeException is Exception with Throwable.toString() as its message
// (Common's ThrowableUtil.ThrowableToString).
    private static X509Certificate2[] GetCertificatesFromBuffers(ByteBuf[] certs)
    {
        X509Certificate2[] x509Certs = new X509Certificate2[certs.Length];

        try
        {
            for (int i = 0; i < certs.Length; i++)
            {
                try
                {
                    using (IOStream @is = new ByteBufInputStream(certs[i], false))
                    {
                        MemoryStream der = new MemoryStream();
                        @is.CopyTo(der);
                        x509Certs[i] = X509CertificateLoader.LoadCertificate(der.ToArray());
                    }
                }
                catch (IOException e)
                {
                    // This is not expected to happen, but re-throw in case it does.
                    throw new Exception(ThrowableUtil.ThrowableToString(e), e);
                }
            }
        }
        finally
        {
            foreach (ByteBuf buf in certs)
            {
                buf.Release();
            }
        }

        return x509Certs;
    }

    // The trusted certificate entries are the CustomTrustStore (the aliases have no counterpart), and the key store
    // type, which only selects the JCA KeyStore implementation, is not used (see BuildKeyStore).
    protected internal static X509ChainPolicy BuildTrustManagerFactory(
            X509Certificate2[] certCollection, X509ChainPolicy trustManagerFactory, string keyStoreType)
    {
        X509Certificate2Collection ks = new X509Certificate2Collection();

        foreach (X509Certificate2 cert in certCollection)
        {
            ks.Add(cert);
        }

        // Set up trust manager factory to use our key store.
        if (trustManagerFactory == null)
        {
            trustManagerFactory = new X509ChainPolicy();
        }

        trustManagerFactory.TrustMode = X509ChainTrustMode.CustomRootTrust;
        trustManagerFactory.CustomTrustStore.Clear();
        trustManagerFactory.CustomTrustStore.AddRange(ks);
        trustManagerFactory.RevocationMode = X509RevocationMode.NoCheck;

        return trustManagerFactory;
    }

    // A PKIX trust manager over the configured certificates does not check the validity period of a trust anchor. RFC
    // 5280 6.1: "When the trust anchor is provided in the form of a self-signed certificate, this self-signed
    // certificate is not included as part of the prospective certification path", and 6.1.3 (a)(2) "The certificate
    // validity period includes the current time" applies to "certificate i (for all i in [1..n])" of that path. any
    // other error, or an expired element that is not an anchor, still fails.
    internal static bool OnlyTrustAnchorsExpired(X509Chain chain, X509ChainPolicy trustManagerFactory)
    {
        if (chain == null || trustManagerFactory == null || trustManagerFactory.TrustMode != X509ChainTrustMode.CustomRootTrust)
        {
            return false;
        }

        foreach (X509ChainStatus status in chain.ChainStatus)
        {
            if (status.Status != X509ChainStatusFlags.NotTimeValid)
            {
                return false;
            }
        }

        bool anchorExpired = false;

        foreach (X509ChainElement element in chain.ChainElements)
        {
            X509ChainStatusFlags flags = X509ChainStatusFlags.NoError;

            foreach (X509ChainStatus status in element.ChainElementStatus)
            {
                flags |= status.Status;
            }

            if (flags == X509ChainStatusFlags.NoError)
            {
                continue;
            }
            if (flags != X509ChainStatusFlags.NotTimeValid || !IsTrustAnchor(element.Certificate, trustManagerFactory))
            {
                return false;
            }

            anchorExpired = true;
        }

        return anchorExpired;
    }

    private static bool IsTrustAnchor(X509Certificate2 certificate, X509ChainPolicy trustManagerFactory)
    {
        foreach (X509Certificate2 anchor in trustManagerFactory.CustomTrustStore)
        {
            if (anchor.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span))
            {
                return true;
            }
        }

        return false;
    }

    // OpenSSL can select the first of several distinct trust anchors with the same subject.
    internal static bool TryAlternateTrustAnchor(X509Chain chain, X509Certificate2 leaf)
    {
        X509ChainPolicy policy = chain.ChainPolicy;
        if (policy.TrustMode != X509ChainTrustMode.CustomRootTrust || policy.CustomTrustStore.Count < 2 ||
            chain.ChainElements.Count < 2 || chain.ChainStatus.Length == 0)
        {
            return false;
        }

        X509Certificate2 selected = chain.ChainElements[^1].Certificate;
        foreach (X509ChainStatus status in chain.ChainStatus)
        {
            if (status.Status != X509ChainStatusFlags.NotSignatureValid)
            {
                return false;
            }
        }

        foreach (X509Certificate2 anchor in policy.CustomTrustStore)
        {
            if (anchor.RawDataMemory.Span.SequenceEqual(selected.RawDataMemory.Span) ||
                !anchor.SubjectName.RawData.AsSpan().SequenceEqual(selected.SubjectName.RawData))
            {
                continue;
            }

            using var alternative = new X509Chain();
            alternative.ChainPolicy = policy.Clone();
            alternative.ChainPolicy.VerificationFlags &= ~X509VerificationFlags.IgnoreInvalidName;
            alternative.ChainPolicy.CustomTrustStore.Clear();
            alternative.ChainPolicy.CustomTrustStore.Add(anchor);

            if (alternative.Build(leaf))
            {
                return true;
            }
        }

        return false;
    }

    protected internal static SslStreamCertificateContext BuildKeyManagerFactory(X509Certificate2[] certChainFile,
                                                    string keyAlgorithm, AsymmetricAlgorithm key,
                                                    string keyPassword, SslStreamCertificateContext kmf,
                                                    string keyStore)
    {
        return BuildKeyManagerFactory(certChainFile, keyAlgorithm, key, keyPassword, kmf, keyStore,
                X509KeyStorageFlags.DefaultKeySet);
    }

    protected static SslStreamCertificateContext BuildKeyManagerFactory(X509Certificate2[] certChainFile,
                                                    string keyAlgorithm, AsymmetricAlgorithm key,
                                                    string keyPassword, SslStreamCertificateContext kmf,
                                                    string keyStore, X509KeyStorageFlags flags)
    {
        char[] keyPasswordChars = KeyStorePassword(keyPassword);
        byte[] ks = BuildKeyStore(certChainFile, key, keyPasswordChars, keyStore);

        try
        {
            return BuildKeyManagerFactory(ks, keyAlgorithm, keyPasswordChars, kmf, flags);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ks);
        }
    }

    // CLR: kmf.init(ks, password) loads the key entry back from the PKCS #12 key store (X509CertificateLoader.
    // LoadPkcs12Collection) and creates the context with the leaf certificate that carries the key and the other
    // certificates as the chain (SslStreamCertificateContext.Create(target, additionalCertificates, offline:
    // true): "target: The server certificate", "Supplementary certificates used to build the certificate chain",
    // and offline means "only available X509Certificate stores should be searched for missing certificates",
    // https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstreamcertificatecontext.create?view=net-10.0).
    // The round trip gives the persisted key an SslStream server certificate needs. A key store without a key
    // entry is the UnrecoverableKeyException, a CryptographicException.
    internal static SslStreamCertificateContext BuildKeyManagerFactory(byte[] ks,
                                                    string keyAlgorithm,
                                                    char[] keyPasswordChars, SslStreamCertificateContext kmf,
                                                    X509KeyStorageFlags flags = X509KeyStorageFlags.DefaultKeySet)
    {
        // Set up key manager factory to use our key store
        X509Certificate2Collection entries =
                X509CertificateLoader.LoadPkcs12Collection(ks, new string(keyPasswordChars), flags);
        X509Certificate2 target = null;
        X509Certificate2Collection additionalCertificates = new X509Certificate2Collection();

        foreach (X509Certificate2 cert in entries)
        {
            if (target == null && cert.HasPrivateKey)
            {
                target = cert;
            }
            else
            {
                additionalCertificates.Add(cert);
            }
        }

        if (target == null)
        {
            throw new CryptographicException("The key store has no private key entry.");
        }

        SslStreamCertificateContext context = SslStreamCertificateContext.Create(target, additionalCertificates, true);
        // When the entry that is not the target was finalized, the SslStream server failed with
        // SEC_E_UNKNOWN_CREDENTIALS (0x8009030D) in AcquireCredentialsHandle (measured 2026-11-26: 18 of 18
        // JdkSslEngineTest.TestRSASSAPSS cases with a forced GC.Collect + WaitForPendingFinalizers after loading the
        // key stores; intermittently in full test runs without, where the handshake raced the finalizer).
        KEY_STORE_ENTRIES.AddOrUpdate(context, entries);
        return context;
    }

    private static readonly ConditionalWeakTable<SslStreamCertificateContext, X509Certificate2Collection> KEY_STORE_ENTRIES =
        new ConditionalWeakTable<SslStreamCertificateContext, X509Certificate2Collection>();

    internal static char[] KeyStorePassword(string keyPassword)
    {
        return keyPassword == null ? EmptyArrays.EMPTY_CHARS : keyPassword.ToCharArray();
    }
}
