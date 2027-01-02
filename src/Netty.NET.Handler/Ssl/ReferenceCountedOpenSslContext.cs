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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal abstract class ReferenceCountedOpenSslContext : SslContext, IReferenceCounted
{
    private static readonly OpenSslCertificateCompressionConfig DefaultCertificateCompressionConfig =
        OpenSslCertificateCompressionConfig.NewBuilder()
            .AddAlgorithm(ZlibCertificateCompressionAlgorithm.INSTANCE, OpenSslCertificateCompressionConfig.AlgorithmMode.Both)
            .Build();

    private readonly List<IOpenSslCredential> _credentials = new();

    private static readonly int? DhKeyLength = int.TryParse(SystemPropertyUtil.Get("jdk.tls.ephemeralDHKeySize"),
        out int length) ? length : null;
    private static readonly bool UseTasks = SystemPropertyUtil.GetBoolean("io.netty.handler.ssl.openssl.useTasks", true);
    private static readonly ResourceLeakDetector<ReferenceCountedOpenSslContext> LeakDetector =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<ReferenceCountedOpenSslContext>(
            typeof(ReferenceCountedOpenSslContext));

    private static readonly IOpenSslApplicationProtocolNegotiator NONE_PROTOCOL_NEGOTIATOR =
        new OpenSslDefaultApplicationProtocolNegotiator(ApplicationProtocolConfig.DISABLED);

    private readonly ReaderWriterLockSlim _ctxLock = new();
    private readonly ContextReference _refCnt;
    private readonly IResourceLeakTracker<ReferenceCountedOpenSslContext> _leak;
    private readonly IOpenSslApplicationProtocolNegotiator _apn;
    private readonly int _mode;
    private readonly IList<string> _ciphers;
    private SSLContext _ctx;

    protected ReferenceCountedOpenSslContext(int mode, IEnumerable<string> ciphers, ICipherSuiteFilter cipherFilter,
        bool startTls, bool leakDetection, bool? useTasks = null, string[] enabledProtocols = null,
        bool enableOcsp = false, ApplicationProtocolConfig apn = null,
        IOpenSslPrivateKeyMethod privateKeyMethod = null,
        IOpenSslAsyncPrivateKeyMethod asyncPrivateKeyMethod = null, string[] groups = null,
        int? maxCertificateList = null, bool tlsFalseStart = false,
        OpenSslCertificateCompressionConfig certCompressionConfig = null,
        List<IOpenSslCredential> credentials = null, int? tmpDhKeyLength = null) : base(startTls)
    {
        if (privateKeyMethod != null && asyncPrivateKeyMethod != null)
        {
            throw new ArgumentException("You can only use IOpenSslAsyncPrivateKeyMethod or IOpenSslPrivateKeyMethod.");
        }

        OpenSsl.EnsureAvailability();
        if (mode != SSL.SSL_MODE_SERVER && mode != SSL.SSL_MODE_CLIENT)
        {
            throw new ArgumentException("mode must be either SSL_MODE_SERVER or SSL_MODE_CLIENT", nameof(mode));
        }

        if (certCompressionConfig == null && !IsCertificateCompressionDisabled(mode) && OpenSsl.IsBoringSSL())
        {
            certCompressionConfig = DefaultCertificateCompressionConfig;
        }

        _apn = ToNegotiator(apn);
        _mode = mode;
        TlsFalseStart = tlsFalseStart;
        EnableOcsp = enableOcsp;
        Protocols = enabledProtocols == null ? OpenSsl.DefaultProtocols(IsClient()) : (string[])enabledProtocols.Clone();
        EnabledProtocols = ReferenceCountedOpenSslEngine.ToEnabledProtocols(Protocols);
        _refCnt = new ContextReference(this);
        ArgumentNullException.ThrowIfNull(cipherFilter);
        string[] suites = cipherFilter.FilterCipherSuites(ciphers, OpenSsl.DefaultCiphers, OpenSsl.AvailableJavaCipherSuites());
        var unique = new HashSet<string>();
        var ordered = new List<string>();
        foreach (string suite in suites)
        {
            if (unique.Add(suite))
            {
                ordered.Add(suite);
            }
        }

        _ciphers = ordered.AsReadOnly();
        _leak = leakDetection ? LeakDetector.Track(this) : null;
        bool success = false;
        try
        {
            bool tlsv13Supported = OpenSsl.IsTlsv13Supported();
            int protocols = SSL.SSL_PROTOCOL_SSLV3 | SSL.SSL_PROTOCOL_TLSV1
                | SSL.SSL_PROTOCOL_TLSV1_1 | SSL.SSL_PROTOCOL_TLSV1_2;
            if (tlsv13Supported)
            {
                protocols |= SSL.SSL_PROTOCOL_TLSV1_3;
            }

            try
            {
                _ctx = SSLContext.Make(protocols, mode);
            }
            catch (Exception cause)
            {
                throw new AuthenticationException("failed to create an SSL_CTX", cause);
            }

            var legacy = new StringBuilder();
            var tls13 = new StringBuilder();
            try
            {
                if (_ciphers.Count > 0)
                {
                    CipherSuiteConverter.ConvertToCipherStrings(_ciphers, legacy, tls13, false);
                }

                SSLContext.SetCipherSuite(_ctx, legacy.ToString(), false);
                if (tlsv13Supported)
                {
                    SSLContext.SetCipherSuite(_ctx, tls13.ToString(), true);
                    HasTlsv13Cipher = tls13.Length > 0;
                }
            }
            catch (Exception cause)
            {
                throw new AuthenticationException("failed to set cipher suite: " + string.Join(", ", _ciphers), cause);
            }

            int options = SSLContext.GetOptions(_ctx) | SSL.SSL_OP_NO_SSLV3 | SSL.SSL_OP_NO_TLSV1
                | SSL.SSL_OP_NO_TLSV1_1 | SSL.SSL_OP_CIPHER_SERVER_PREFERENCE | SSL.SSL_OP_NO_COMPRESSION
                | SSL.SSL_OP_NO_TICKET;
            if (legacy.Length == 0)
            {
                options |= SSL.SSL_OP_NO_TLSV1_2;
            }

            if (!tlsv13Supported)
            {
                options |= SSL.SSL_OP_NO_TLSV1_3;
            }

            SSLContext.SetOptions(_ctx, options);
            SSLContext.SetMode(_ctx, SSLContext.GetMode(_ctx) | SSL.SSL_MODE_ACCEPT_MOVING_WRITE_BUFFER);
            IList<string> nextProtoList = _apn.Protocols();
            if (nextProtoList.Count > 0)
            {
                int selectorBehavior = OpenSslSelectorFailureBehavior(_apn.SelectorFailureBehavior());
                if (_apn.Protocol() is ApplicationProtocolConfig.Protocol.NPN or ApplicationProtocolConfig.Protocol.NPN_AND_ALPN)
                {
                    SSLContext.SetNpnProtos(_ctx, nextProtoList, selectorBehavior);
                }

                if (_apn.Protocol() is ApplicationProtocolConfig.Protocol.ALPN or ApplicationProtocolConfig.Protocol.NPN_AND_ALPN)
                {
                    SSLContext.SetAlpnProtos(_ctx, nextProtoList, selectorBehavior);
                }
            }

            if (EnableOcsp)
            {
                SSLContext.EnableOcsp(_ctx, IsClient());
            }

            SSLContext.SetUseTasks(_ctx, useTasks ?? UseTasks);
            if (privateKeyMethod != null)
            {
                SSLContext.SetPrivateKeyMethod(_ctx, new PrivateKeyMethod(_ctx.State.Engines, privateKeyMethod));
            }

            if (asyncPrivateKeyMethod != null)
            {
                SSLContext.SetPrivateKeyMethod(_ctx, new AsyncPrivateKeyMethod(_ctx.State.Engines, asyncPrivateKeyMethod));
            }

            if (certCompressionConfig != null)
            {
                foreach (var pair in certCompressionConfig)
                {
                    var algorithm = new CompressionAlgorithm(_ctx.State.Engines, pair.Algorithm());
                    int direction = pair.Mode() switch
                    {
                        OpenSslCertificateCompressionConfig.AlgorithmMode.Compress => SSL.SSL_CERT_COMPRESSION_DIRECTION_COMPRESS,
                        OpenSslCertificateCompressionConfig.AlgorithmMode.Decompress => SSL.SSL_CERT_COMPRESSION_DIRECTION_DECOMPRESS,
                        OpenSslCertificateCompressionConfig.AlgorithmMode.Both => SSL.SSL_CERT_COMPRESSION_DIRECTION_BOTH,
                        _ => throw new InvalidOperationException()
                    };
                    SSLContext.AddCertificateCompressionAlgorithm(_ctx, direction, algorithm);
                }
            }

            tmpDhKeyLength ??= DhKeyLength;
            if (tmpDhKeyLength.HasValue)
            {
                SSLContext.SetTmpDHLength(_ctx, tmpDhKeyLength.Value);
                HasTmpDhKeys = true;
            }

            if (maxCertificateList.HasValue)
            {
                SSLContext.SetMaxCertList(_ctx, MaxCertificateListBytes(maxCertificateList.Value));
            }

            if (groups == null)
            {
                groups = OpenSsl.NamedGroups;
            }
            else
            {
                var converted = new List<string>(groups.Length);
                foreach (string group in groups)
                {
                    string name = GroupsConverter.ToOpenSsl(group);
                    if (!converted.Contains(name))
                    {
                        converted.Add(name);
                    }
                }

                groups = converted.ToArray();
            }

            if (groups.Length > 0 && !SSLContext.SetCurvesList(_ctx, groups))
            {
                string message = "failed to set curves / groups suite: [" + string.Join(", ", groups) + "]";
                int error = SSL.GetLastErrorNumber();
                if (error != 0)
                {
                    message += ". " + SSL.GetErrorString(unchecked((uint)error));
                }

                throw new AuthenticationException(message);
            }

            Groups = groups;

            if (credentials != null)
            {
                foreach (IOpenSslCredential credential in credentials)
                {
                    AddCredential(credential);
                }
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

    private void AddCredential(IOpenSslCredential credential)
    {
        if (credential is not IOpenSslCredentialPointer pointer)
        {
            var cause = new ArgumentException("Unsupported credential type: " + credential);
            try
            {
                credential.Release();
            }
            catch (Exception suppressed)
            {
                ThrowableUtil.AddSuppressed(cause, suppressed);
            }

            throw cause;
        }

        // A failed retain must not be followed by a release that masks the original error.
        credential.Retain();
        try
        {
            _credentials.Add(credential);
            SSLContext.AddCredential(_ctx, pointer.CredentialAddress());
        }
        catch (Exception cause)
        {
            _credentials.Remove(credential);
            credential.Release();
            throw new AuthenticationException("Failed to add credential to SSL context", cause);
        }
    }

    private static bool IsCertificateCompressionDisabled(int mode)
    {
        string property = mode == SSL.SSL_MODE_CLIENT
            ? "jdk.tls.client.disableExtensions" : "jdk.tls.server.disableExtensions";
        string disabledExtensions = SystemPropertyUtil.Get(property);
        if (disabledExtensions != null)
        {
            foreach (string extension in disabledExtensions.Split(','))
            {
                if (extension.Trim() == "compress_certificate")
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static int MaxCertificateListBytes(int maxCertificateListBytes)
    {
        const int MIN_MAX_CERTIFICATE_LIST_BYTES = 16 * 1024;
        return maxCertificateListBytes > 0
            ? Math.Max(maxCertificateListBytes, MIN_MAX_CERTIFICATE_LIST_BYTES)
            : maxCertificateListBytes;
    }

    internal bool HasTmpDhKeys { get; }

    internal string[] Groups { get; }
    internal ReaderWriterLockSlim CtxLock => _ctxLock;

    internal SSLContext Ctx => _ctx;

    protected const int VerifyDepth = 10;

    internal virtual OpenSslSessionContext SessionContext()
    {
        return null;
    }

    protected static IX509TrustManager ChooseTrustManager(X509Certificate2[] trustCertCollection,
        IX509TrustManager trustManager, string targetHost)
    {
        if (trustCertCollection != null)
        {
            return new OpenSslX509TrustManager(BuildTrustManagerFactory(trustCertCollection, null, null),
                null, targetHost);
        }

        return trustManager ?? new OpenSslX509TrustManager(new X509ChainPolicy(), null, targetHost);
    }

    public override IApplicationProtocolNegotiator ApplicationProtocolNegotiator()
    {
        return _apn;
    }

    internal static IOpenSslApplicationProtocolNegotiator ToNegotiator(ApplicationProtocolConfig config)
    {
        if (config == null || config.NegotiationProtocol() == ApplicationProtocolConfig.Protocol.NONE)
        {
            return NONE_PROTOCOL_NEGOTIATOR;
        }

        if (config.NegotiationProtocol() is not (ApplicationProtocolConfig.Protocol.ALPN
            or ApplicationProtocolConfig.Protocol.NPN or ApplicationProtocolConfig.Protocol.NPN_AND_ALPN))
        {
            throw new NotSupportedException(config.NegotiationProtocol().ToString());
        }

        if (config.ListenerFailure() is not (ApplicationProtocolConfig.SelectedListenerFailureBehavior.ACCEPT
            or ApplicationProtocolConfig.SelectedListenerFailureBehavior.CHOOSE_MY_LAST_PROTOCOL))
        {
            throw new NotSupportedException("OpenSSL provider does not support " + config.ListenerFailure() + " behavior");
        }

        if (config.SelectorFailure() is not (ApplicationProtocolConfig.SelectorFailureBehavior.NO_ADVERTISE
            or ApplicationProtocolConfig.SelectorFailureBehavior.CHOOSE_MY_LAST_PROTOCOL))
        {
            throw new NotSupportedException("OpenSSL provider does not support " + config.SelectorFailure() + " behavior");
        }

        return new OpenSslDefaultApplicationProtocolNegotiator(config);
    }

    private static int OpenSslSelectorFailureBehavior(ApplicationProtocolConfig.SelectorFailureBehavior behavior)
    {
        switch (behavior)
        {
            case ApplicationProtocolConfig.SelectorFailureBehavior.NO_ADVERTISE:
                return SSL.SSL_SELECTOR_FAILURE_NO_ADVERTISE;
            case ApplicationProtocolConfig.SelectorFailureBehavior.CHOOSE_MY_LAST_PROTOCOL:
                return SSL.SSL_SELECTOR_FAILURE_CHOOSE_MY_LAST_PROTOCOL;
            default:
                throw new InvalidOperationException("Unexpected behavior: " + behavior);
        }
    }

    protected internal override SslHandler NewHandler(IByteBufAllocator alloc, bool startTls, IExecutor delegatedTaskExecutor)
    {
        return new SslHandler(NewEngine0(alloc, null, -1, false), startTls, delegatedTaskExecutor);
    }

    protected internal override SslHandler NewHandler(IByteBufAllocator alloc, bool startTls)
    {
        return NewHandler(alloc, null, -1, startTls);
    }

    protected internal override SslHandler NewHandler(IByteBufAllocator alloc, string host, int port, bool startTls)
    {
        return new SslHandler(NewEngine0(alloc, host, port, false), startTls);
    }

    internal string[] Protocols { get; }
    internal string[] EnabledProtocols { get; }
    internal bool TlsFalseStart { get; }
    internal bool EnableOcsp { get; }
    internal bool HasTlsv13Cipher { get; }

    public sealed override bool IsClient()
    {
        return _mode == SSL.SSL_MODE_CLIENT;
    }

    public sealed override IList<string> CipherSuites()
    {
        return _ciphers;
    }

    internal IntPtr SslCtxPointer()
    {
        _ctxLock.EnterReadLock();
        try
        {
            return SSLContext.GetSslCtx(_ctx ?? throw new IllegalReferenceCountException());
        }
        finally
        {
            _ctxLock.ExitReadLock();
        }
    }

    private volatile int _bioNonApplicationBufferSize = Math.Max(1,
        SystemPropertyUtil.GetInt("io.netty.handler.ssl.openssl.bioNonApplicationBufferSize", 2048));

    internal void SetBioNonApplicationBufferSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        _bioNonApplicationBufferSize = size;
    }

    internal int GetBioNonApplicationBufferSize()
    {
        return _bioNonApplicationBufferSize;
    }

    internal ReferenceCountedOpenSslEngine NewEngine(IByteBufAllocator alloc, string peerHost = null, int peerPort = -1)
    {
        return NewEngine0(alloc, peerHost, peerPort, true);
    }

    internal virtual ReferenceCountedOpenSslEngine NewEngine0(IByteBufAllocator alloc, string peerHost, int peerPort,
        bool jdkCompatibilityMode)
    {
        return new ReferenceCountedOpenSslEngine(this, alloc, peerHost, peerPort, jdkCompatibilityMode, true);
    }

    internal virtual SSL.Connection NewConnection(string peerHost = null, int peerPort = -1)
    {
        Retain();
        try
        {
            return new SSL.Connection(_ctx, IsServer(), this, peerHost, peerPort);
        }
        catch
        {
            Release();
            throw;
        }
    }

    private void Destroy()
    {
        _ctxLock.EnterWriteLock();
        try
        {
            if (_ctx != null)
            {
                if (EnableOcsp)
                {
                    SSLContext.DisableOcsp(_ctx);
                }

                SSLContext.Free(_ctx);
                _ctx = null;
                SessionContext()?.Destroy();
                foreach (IOpenSslCredential credential in _credentials)
                {
                    credential.Release();
                }

                _credentials.Clear();
            }
        }
        finally
        {
            _ctxLock.ExitWriteLock();
        }
    }

    protected void ReleaseIfNeeded()
    {
        // Finalization also runs when the constructor failed before allocating the reference.
        if (_refCnt != null && RefCnt() > 0)
        {
            ReferenceCountUtil.SafeRelease(this);
        }
    }

    public int RefCnt()
    {
        return _refCnt.RefCnt();
    }

    public IReferenceCounted Retain()
    {
        _refCnt.Retain();
        return this;
    }

    public IReferenceCounted Retain(int increment)
    {
        _refCnt.Retain(increment);
        return this;
    }

    public IReferenceCounted Touch()
    {
        _refCnt.Touch();
        return this;
    }

    public IReferenceCounted Touch(object hint)
    {
        _refCnt.Touch(hint);
        return this;
    }

    public bool Release()
    {
        return _refCnt.Release();
    }

    public bool Release(int decrement)
    {
        return _refCnt.Release(decrement);
    }

    private sealed class ContextReference : AbstractReferenceCounted
    {
        private readonly ReferenceCountedOpenSslContext _owner;

        internal ContextReference(ReferenceCountedOpenSslContext owner)
        {
            _owner = owner;
        }

        public override IReferenceCounted Touch(object hint)
        {
            _owner._leak?.Record(hint);
            return _owner;
        }

        protected override void Deallocate()
        {
            try
            {
                _owner.Destroy();
            }
            finally
            {
                _owner._leak?.Close(_owner);
            }
        }
    }

    internal static void SetVerifyCallback(SSLContext ctx, IX509TrustManager manager)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(manager);
        bool retained = false;
        try
        {
            ctx.DangerousAddRef(ref retained);
            SetVerifyCallback(ctx, ctx.State.Engines, manager);
        }
        finally
        {
            if (retained)
            {
                ctx.DangerousRelease();
            }
        }
    }

    private static void SetVerifyCallback(SSLContext ctx, OpenSslEngineMap engines, IX509TrustManager manager)
    {
        bool server = ctx.State.Mode == SSL.SSL_MODE_SERVER;
        SSLContext.SetCertVerifyCallback(ctx, manager is IX509ExtendedTrustManager extended
            ? new ExtendedTrustManagerVerifyCallback(engines, extended, server)
            : new TrustManagerVerifyCallback(engines, manager, server));

        if (!server)
        {
            return;
        }

        X509Certificate2[] issuers = manager.GetAcceptedIssuers();
        if (issuers == null || issuers.Length == 0)
        {
            return;
        }

        IntPtr bio = ToBIO(UnpooledByteBufAllocator.Default, issuers);
        try
        {
            if (!SSLContext.SetCACertificateBio(ctx, bio))
            {
                string message = "unable to setup accepted issuers for trustmanager " + manager;
                int error = SSL.GetLastErrorNumber();
                if (error != 0)
                {
                    message += ". " + SSL.GetErrorString(unchecked((uint)error));
                }

                throw new AuthenticationException(message);
            }
        }
        finally
        {
            FreeBio(bio);
        }
    }

    private sealed class CompressionAlgorithm(OpenSslEngineMap engines,
        IOpenSslCertificateCompressionAlgorithm algorithm) : ICertificateCompressionAlgo
    {
        public byte[] Compress(IntPtr ssl, byte[] input)
        {
            return algorithm.Compress(RetrieveEngine(engines, ssl).ExtendedSession.Engine, input);
        }

        public byte[] Decompress(IntPtr ssl, int uncompressedLen, byte[] input)
        {
            return algorithm.Decompress(RetrieveEngine(engines, ssl).ExtendedSession.Engine, uncompressedLen, input);
        }

        public int AlgorithmId()
        {
            return algorithm.AlgorithmId();
        }
    }

    private static SSL.Connection RetrieveEngine(OpenSslEngineMap engines, IntPtr ssl)
    {
        var connection = engines.Get(ssl);
        if (connection?.ExtendedSession?.Engine == null)
        {
            throw new AuthenticationException("Could not find a ReferenceCountedOpenSslEngine for sslPointer " + ssl);
        }

        return connection;
    }

    private static byte[] VerifyResult(byte[] result)
    {
        return result ?? throw new CryptographicException("Private key method returned null.");
    }

    internal sealed class AsyncPrivateKeyMethod(OpenSslEngineMap engines, IOpenSslAsyncPrivateKeyMethod keyMethod)
        : IAsyncSSLPrivateKeyMethod
    {
        public Task<byte[]> Sign(IntPtr ssl, int signatureAlgorithm, byte[] input)
        {
            var connection = RetrieveEngine(engines, ssl);
            return VerifyResultAsync(connection, keyMethod.Sign(connection.ExtendedSession.Engine, signatureAlgorithm, input));
        }

        public Task<byte[]> Decrypt(IntPtr ssl, byte[] input)
        {
            var connection = RetrieveEngine(engines, ssl);
            return VerifyResultAsync(connection, keyMethod.Decrypt(connection.ExtendedSession.Engine, input));
        }

        private static async Task<byte[]> VerifyResultAsync(SSL.Connection connection, Task<byte[]> operation)
        {
            byte[] result = await operation.ConfigureAwait(false);
            try
            {
                return VerifyResult(result);
            }
            catch (CryptographicException cause)
            {
                connection.InitHandshakeException(cause);
                throw;
            }
        }
    }

    internal sealed class PrivateKeyMethod(OpenSslEngineMap engines, IOpenSslPrivateKeyMethod keyMethod)
        : IAsyncSSLPrivateKeyMethod
    {
        Task<byte[]> IAsyncSSLPrivateKeyMethod.Sign(IntPtr ssl, int signatureAlgorithm, byte[] input)
        {
            return Task.FromResult(Sign(ssl, signatureAlgorithm, input));
        }

        Task<byte[]> IAsyncSSLPrivateKeyMethod.Decrypt(IntPtr ssl, byte[] input)
        {
            return Task.FromResult(Decrypt(ssl, input));
        }

        internal byte[] Sign(IntPtr ssl, int signatureAlgorithm, byte[] input)
        {
            var connection = RetrieveEngine(engines, ssl);
            try
            {
                return VerifyResult(keyMethod.Sign(connection.ExtendedSession.Engine, signatureAlgorithm, input));
            }
            catch (Exception cause)
            {
                connection.InitHandshakeException(cause);
                throw;
            }
        }

        internal byte[] Decrypt(IntPtr ssl, byte[] input)
        {
            var connection = RetrieveEngine(engines, ssl);
            try
            {
                return VerifyResult(keyMethod.Decrypt(connection.ExtendedSession.Engine, input));
            }
            catch (Exception cause)
            {
                connection.InitHandshakeException(cause);
                throw;
            }
        }
    }

    internal static OpenSslKeyMaterialProvider ProviderFor(IOpenSslKeyManagerFactory factory,
        IX509KeyManager keyManager, string password)
    {
        if (factory is OpenSslX509KeyManagerFactory populated)
        {
            return populated.NewProvider();
        }

        if (factory is OpenSslCachingX509KeyManagerFactory caching)
        {
            return caching.NewProvider(password, keyManager);
        }

        // Without an explicit caching factory the material may change at runtime.
        return new OpenSslKeyMaterialProvider(keyManager, password);
    }

    internal static OpenSslX509KeyManagerFactory CertChainToKeyManagerFactory(X509Certificate2[] chain,
        object key, string password)
    {
        var factory = new OpenSslX509KeyManagerFactory();
        factory.Init(new SingleKeyManager(chain, key), password, SingleKeyManager.Alias);
        return factory;
    }

    internal static void SetCertificateCallback(SSLContext ctx, OpenSslKeyMaterialProvider provider, bool hasTmpDhKeys)
    {
        var manager = new OpenSslKeyMaterialManager(provider, hasTmpDhKeys);
        SSLContext.SetCertificateCallback(ctx, ctx.State.Mode == SSL.SSL_MODE_SERVER
            ? new OpenSslServerCertificateCallback(manager)
            : new OpenSslClientCertificateCallback(manager));
    }

    internal static void FreeBio(IntPtr bio)
    {
        if (bio != IntPtr.Zero)
        {
            SSL.FreeBIO(bio);
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, object key)
    {
        if (key == null)
        {
            return IntPtr.Zero;
        }

        IPemEncoded pem = PemPrivateKey.ToPEM(allocator, true, key);
        try
        {
            return ToBIO(allocator, (IPemEncoded)pem.Retain());
        }
        finally
        {
            pem.Release();
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, params object[] certChain)
    {
        if (certChain == null)
        {
            return IntPtr.Zero;
        }

        ObjectUtil.CheckNonEmpty(certChain, "certChain");

        IPemEncoded pem = PemX509Certificate.ToPEM(allocator, true, certChain);
        try
        {
            return ToBIO(allocator, (IPemEncoded)pem.Retain());
        }
        finally
        {
            pem.Release();
        }
    }

    internal static IntPtr ToBIO(IByteBufAllocator allocator, IPemEncoded pem)
    {
        try
        {
            ByteBuf content = pem.Content();
            if (content.IsDirect())
            {
                return NewBIO(content.RetainedSlice());
            }

            ByteBuf buffer = allocator.DirectBuffer(content.ReadableBytes());
            try
            {
                buffer.WriteBytes(content, content.ReaderIndex(), content.ReadableBytes());
                return NewBIO(buffer.RetainedSlice());
            }
            finally
            {
                try
                {
                    if (pem.IsSensitive())
                    {
                        SslUtils.Zeroout(buffer);
                    }
                }
                finally
                {
                    buffer.Release();
                }
            }
        }
        finally
        {
            pem.Release();
        }
    }

    private static IntPtr NewBIO(ByteBuf buffer)
    {
        try
        {
            IntPtr bio = SSL.NewMemBIO();
            try
            {
                int readable = buffer.ReadableBytes();
                if (SSL.BioWrite(bio, buffer.AsReadOnlySpan(buffer.ReaderIndex(), readable), readable) != readable)
                {
                    throw new InvalidOperationException("Could not write data to memory BIO");
                }

                return bio;
            }
            catch
            {
                SSL.FreeBIO(bio);
                throw;
            }
        }
        finally
        {
            buffer.Release();
        }
    }
}
