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
using System.Globalization;
using System.Text;
using System.Security.Authentication;
using static Netty.NET.Handler.Ssl.SslHandler;
using static Netty.NET.Handler.Ssl.SslHandler.HandshakeStatus;
using static Netty.NET.Handler.Ssl.SslHandler.Status;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal class ReferenceCountedOpenSslEngine : AbstractReferenceCounted, IApplicationProtocolAccessor, IOpenSslEngine
{
    private const int MaxPlaintextLength = 16384;
    private static readonly ResourceLeakDetector<ReferenceCountedOpenSslEngine> LeakDetector =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<ReferenceCountedOpenSslEngine>(
            typeof(ReferenceCountedOpenSslEngine));

    private readonly IResourceLeakTracker<ReferenceCountedOpenSslEngine> _leak;
    private readonly IOpenSslApplicationProtocolNegotiator _apn;
    private volatile string _applicationProtocol;
    private readonly ReferenceCountedOpenSslContext _parentContext;
    private readonly bool _clientMode;
    private readonly SSL.Connection _ssl;
    private readonly ExtendedOpenSslSession _session;
    private readonly ByteBufferBio _networkBio;
    private volatile string[] _enabledProtocols;
    private string[] _groups;
    private bool _hasTlsv13Cipher;
    private volatile ClientAuth _clientAuth;
    private bool _destroyed;
    private List<IOpenSslCredential> _engineCredentials;
    private bool _isInboundDone;
    private bool _outboundClosed;
    private int _maxWrapOverhead;
    private int _maxWrapBufferSize;

    internal IByteBufAllocator Alloc { get; }
    internal bool JdkCompatibilityMode { get; }
    internal bool EnableOcsp => _parentContext.EnableOcsp;

    internal ReferenceCountedOpenSslEngine(ReferenceCountedOpenSslContext context, IByteBufAllocator alloc,
        string peerHost, int peerPort, bool jdkCompatibilityMode, bool leakDetection)
    {
        OpenSsl.EnsureAvailability();
        Alloc = alloc ?? throw new ArgumentNullException(nameof(alloc));
        JdkCompatibilityMode = jdkCompatibilityMode;
        _clientMode = context.IsClient();
        _groups = (string[])context.Groups.Clone();
        _parentContext = context;
        _apn = (IOpenSslApplicationProtocolNegotiator)context.ApplicationProtocolNegotiator();
        context.Retain();
        try
        {
            context.CtxLock.EnterReadLock();
            try
            {
                _ssl = new SSL.Connection(context.Ctx, !_clientMode, context, peerHost, peerPort, releaseParent: false);
            }
            finally
            {
                context.CtxLock.ExitReadLock();
            }

            _session = new ExtendedOpenSslSession(this, _ssl);
            _ssl.ExtendedSession = _session;
            _networkBio = SSL.BioNewByteBuffer(_ssl, context.GetBioNonApplicationBufferSize());
            SetClientAuth(context is ReferenceCountedOpenSslServerContext server ? server.ClientAuthMode : ClientAuth.NONE);
            _hasTlsv13Cipher = context.HasTlsv13Cipher;
            _enabledProtocols = context.EnabledProtocols;
            SetEnabledProtocols0(context.Protocols, !_hasTlsv13Cipher);
            if (_clientMode && SslUtils.IsValidHostNameForSNI(peerHost) && IsValidHostNameForSNI(peerHost))
            {
                SSL.SetTlsExtHostName(_ssl, peerHost);
                _session.SetRequestedServerName(peerHost);
            }
            else if (_clientMode && context is ReferenceCountedOpenSslClientContext { ServerNames: { } names })
            {
                foreach (string name in names)
                {
                    SSL.SetTlsExtHostName(_ssl, name);
                    _session.SetRequestedServerName(name);
                }
            }

            if (context.EnableOcsp)
            {
                SSL.EnableOcsp(_ssl);
            }

            if (!jdkCompatibilityMode)
            {
                SSL.SetMode(_ssl, SSL.GetMode(_ssl) | SSL.SSL_MODE_ENABLE_PARTIAL_WRITE);
            }

            if ((SSL.GetOptions(_ssl) & SSL.SSL_OP_NO_TLSV1_3) == 0 && SystemPropertyUtil.GetBoolean(_clientMode
                    ? "jdk.tls.client.enableSessionTicketExtension" : "jdk.tls.server.enableSessionTicketExtension", true))
            {
                SSL.ClearOptions(_ssl, SSL.SSL_OP_NO_TICKET);
            }

            CalculateMaxWrapOverhead();
            if (context is ReferenceCountedOpenSslClientContext client)
            {
                ConfigureEndpointVerification(client.EndpointIdentificationAlgorithm);
            }

            _leak = leakDetection ? LeakDetector.Track(this) : null;
        }
        catch
        {
            _ssl?.Dispose();
            context.Release();
            throw;
        }
    }

    private void ConfigureEndpointVerification(string endpointIdentificationAlgorithm)
    {
        _ssl.EndpointIdentificationAlgorithm = endpointIdentificationAlgorithm ?? string.Empty;
        if (_clientMode && !string.IsNullOrEmpty(endpointIdentificationAlgorithm))
        {
            if (_ssl.State.Context.Verifier is not ExtendedTrustManagerVerifyCallback)
            {
                throw new NotSupportedException("Endpoint identification requires an extended trust manager.");
            }

            SSL.SetVerify(_ssl, SSL.SSL_CVERIFY_REQUIRED, -1);
        }
    }

    private volatile Predicate<SniServerName>[] _matchers;

    internal void SetSniMatchers(params Predicate<SniServerName>[] matchers)
    {
        _matchers = matchers == null ? null : (Predicate<SniServerName>[])matchers.Clone();
    }

    internal bool CheckSniHostnameMatch(string hostname)
    {
        var matchers = _matchers;
        if (matchers == null || matchers.Length == 0)
        {
            return true;
        }

        // SniServerName preserves the original encoding even for invalid DNS names.
        var name = new SniServerName(hostname);
        foreach (var matcher in matchers)
        {
            if (matcher(name))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsValidHostNameForSNI(string hostname)
    {
        try
        {
            return new IdnMapping { UseStd3AsciiRules = true }.GetAscii(hostname).Length > 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public override IReferenceCounted Touch(object hint)
    {
        _leak?.Record(hint);
        return this;
    }

    protected override void Deallocate()
    {
        Shutdown();
        _leak?.Close(this);
        _parentContext.Release();
    }

    internal IntPtr SslPointer()
    {
        lock (this)
        {
            return _destroyed ? IntPtr.Zero : _ssl.DangerousGetHandle();
        }
    }

    internal void Shutdown()
    {
        lock (this)
        {
            if (!_destroyed)
            {
                _destroyed = true;
                if (_engineCredentials != null)
                {
                    foreach (var credential in _engineCredentials)
                    {
                        credential.Release();
                    }

                    _engineCredentials = null;
                }

                SSL.FreeSSL(_ssl);
                _isInboundDone = _outboundClosed = true;
            }

            SSL.ClearError();
        }
    }

    IOpenSslSession IOpenSslEngine.GetSession()
    {
        return GetSession();
    }

    internal ExtendedOpenSslSession GetSession()
    {
        return _session;
    }

    internal void AddCredential(IOpenSslCredential credential)
    {
        lock (this)
        {
            try
            {
                if (_destroyed)
                {
                    throw new InvalidOperationException("Engine is destroyed");
                }

                if (_handshakeState != HandshakeState.NOT_STARTED)
                {
                    throw new InvalidOperationException("Handshake has already started");
                }

                if (credential is not IOpenSslCredentialPointer)
                {
                    throw new ArgumentException("Unsupported credential type: " + credential);
                }
            }
            catch (Exception cause)
            {
                try
                {
                    credential.Release();
                }
                catch (Exception suppressed)
                {
                    ThrowableUtil.AddSuppressed(cause, suppressed);
                }

                throw;
            }

            // A failed retain must not be followed by a release that masks the original error.
            credential.Retain();
            try
            {
                SSL.AddCredential(_ssl, ((IOpenSslCredentialPointer)credential).CredentialAddress());
                _engineCredentials ??= new List<IOpenSslCredential>();
                _engineCredentials.Add(credential);
            }
            catch (Exception cause)
            {
                credential.Release();
                throw new AuthenticationException("Failed to add credential to SSL engine", cause);
            }
        }
    }

    internal void SetKeyMaterial(IOpenSslKeyMaterial keyMaterial)
    {
        lock (this)
        {
            if (_destroyed)
            {
                return;
            }

            SSL.SetKeyMaterial(_ssl, keyMaterial.CertificateChainAddress(), keyMaterial.PrivateKeyAddress());
        }

        _session.SetLocalCertificate(keyMaterial.CertificateChain());
    }

    internal void SetOcspResponse(byte[] response)
    {
        if (!_parentContext.EnableOcsp)
        {
            throw new InvalidOperationException("OCSP stapling is not enabled");
        }

        if (_clientMode)
        {
            throw new InvalidOperationException("Not a server SSLEngine");
        }

        lock (this)
        {
            if (!_destroyed)
            {
                SSL.SetOcspResponse(_ssl, response);
            }
        }
    }

    internal byte[] GetOcspResponse()
    {
        if (!_parentContext.EnableOcsp)
        {
            throw new InvalidOperationException("OCSP stapling is not enabled");
        }

        if (!_clientMode)
        {
            throw new InvalidOperationException("Not a client SSLEngine");
        }

        lock (this)
        {
            return _destroyed ? Array.Empty<byte>() : SSL.GetOcspResponse(_ssl);
        }
    }

    internal bool IsSessionReused()
    {
        lock (this)
        {
            return !_destroyed && SSL.IsSessionReused(_ssl);
        }
    }

    internal bool IsTLSv13()
    {
        lock (this)
        {
            return !_destroyed && SSL.GetVersionInt(_ssl) == 0x0304;
        }
    }

    internal string[] AuthMethods()
    {
        lock (this)
        {
            return _destroyed ? Array.Empty<string>() : SSL.AuthenticationMethods(_ssl);
        }
    }

    internal bool IsInboundDone()
    {
        lock (this)
        {
            return _isInboundDone;
        }
    }

    internal bool IsOutboundDone()
    {
        lock (this)
        {
            return _outboundClosed && (_destroyed || SSL.BioLengthNonApplication(_networkBio) == 0);
        }
    }

    private enum HandshakeState
    {
        NOT_STARTED,
        STARTED_IMPLICITLY,
        STARTED_EXPLICITLY,
        FINISHED
    }

    private HandshakeState _handshakeState;
    private bool _needTask;
    private bool _receivedShutdown;
    private Exception _pendingException;
    private int _wrapSinkLength = -1;

    internal void BeginHandshake()
    {
        lock (this)
        {
            switch (_handshakeState)
            {
                case HandshakeState.STARTED_IMPLICITLY:
                    CheckEngineClosed();
                    _handshakeState = HandshakeState.STARTED_EXPLICITLY;
                    CalculateMaxWrapOverhead();
                    break;
                case HandshakeState.STARTED_EXPLICITLY:
                    break;
                case HandshakeState.FINISHED:
                    throw new AuthenticationException("renegotiation unsupported");
                case HandshakeState.NOT_STARTED:
                    _handshakeState = HandshakeState.STARTED_EXPLICITLY;
                    _needTask = Handshake() == NEED_TASK;
                    CalculateMaxWrapOverhead();
                    break;
            }
        }
    }

    private void CheckEngineClosed()
    {
        if (_destroyed)
        {
            throw new AuthenticationException("engine closed");
        }
    }

    internal string GetApplicationProtocol()
    {
        return _applicationProtocol;
    }

    internal string GetHandshakeApplicationProtocol()
    {
        return _applicationProtocol;
    }

    public string GetNegotiatedApplicationProtocol()
    {
        return _applicationProtocol;
    }

    private void SelectApplicationProtocol()
    {
        if (_apn.Protocol() == ApplicationProtocolConfig.Protocol.NONE)
        {
            return;
        }

        // The remote peer may not support the extension.
        string applicationProtocol = _apn.Protocol() switch
        {
            ApplicationProtocolConfig.Protocol.NPN => SSL.GetNextProtoNegotiated(_ssl),
            ApplicationProtocolConfig.Protocol.NPN_AND_ALPN => SSL.GetAlpnSelected(_ssl) ?? SSL.GetNextProtoNegotiated(_ssl),
            _ => SSL.GetAlpnSelected(_ssl)
        };

        if (applicationProtocol != null)
        {
            _applicationProtocol = SelectApplicationProtocol(_apn.Protocols(),
                _apn.SelectedListenerFailureBehavior(), applicationProtocol);
        }
    }

    private static string SelectApplicationProtocol(IList<string> protocols,
        ApplicationProtocolConfig.SelectedListenerFailureBehavior behavior, string applicationProtocol)
    {
        if (behavior == ApplicationProtocolConfig.SelectedListenerFailureBehavior.ACCEPT
            || protocols.Contains(applicationProtocol))
        {
            return applicationProtocol;
        }

        if (behavior == ApplicationProtocolConfig.SelectedListenerFailureBehavior.CHOOSE_MY_LAST_PROTOCOL)
        {
            return protocols[^1];
        }

        throw new AuthenticationException("unknown protocol " + applicationProtocol);
    }

    internal ExtendedOpenSslSession GetHandshakeSession()
    {
        lock (this)
        {
            return _handshakeState is HandshakeState.STARTED_EXPLICITLY or HandshakeState.STARTED_IMPLICITLY
                ? GetSession() : null;
        }
    }

    internal bool IsHandshakeFinished()
    {
        lock (this)
        {
            return _handshakeState == HandshakeState.FINISHED;
        }
    }

    internal HandshakeStatus GetHandshakeStatus()
    {
        lock (this)
        {
            if (_handshakeState != HandshakeState.NOT_STARTED && !_destroyed &&
                (_handshakeState != HandshakeState.FINISHED || IsInboundDone() || IsOutboundDone()))
            {
                return _needTask ? NEED_TASK : PendingStatus();
            }

            return NOT_HANDSHAKING;
        }
    }

    private HandshakeStatus PendingStatus()
    {
        return SSL.BioLengthNonApplication(_networkBio) > 0 ? NEED_WRAP : NEED_UNWRAP;
    }

    internal Action GetDelegatedTask(Action completeCallback = null)
    {
        lock (this)
        {
            var task = _destroyed ? null : SSL.GetTask(_ssl);
            if (task == null)
            {
                return null;
            }

            return () =>
            {
                lock (this)
                {
                    if (!_destroyed)
                    {
                        task.Run(() => RunAndResetNeedTask(completeCallback));
                    }
                }
            };
        }
    }

    private void RunAndResetNeedTask(Action completeCallback)
    {
        lock (this)
        {
            if (_destroyed)
            {
                return;
            }

            try
            {
                if (_handshakeState != HandshakeState.FINISHED && SSL.DoHandshake(_ssl) <= 0)
                {
                    SSL.ClearError();
                }
            }
            finally
            {
                _needTask = false;
            }
        }

        completeCallback?.Invoke();
    }

    private HandshakeStatus Handshake()
    {
        if (_needTask)
        {
            return NEED_TASK;
        }

        if (_handshakeState == HandshakeState.FINISHED)
        {
            return FINISHED;
        }

        CheckEngineClosed();
        if (_pendingException != null || _ssl.PendingException != null)
        {
            if (SSL.DoHandshake(_ssl) <= 0)
            {
                SSL.ClearError();
            }

            return HandshakeException();
        }

        int code = SSL.DoHandshake(_ssl);
        if (code <= 0)
        {
            int error = SSL.GetError(_ssl, code);
            if (error is SSL.SSL_ERROR_WANT_READ or SSL.SSL_ERROR_WANT_WRITE)
            {
                return PendingStatus();
            }

            if (error is SSL.SSL_ERROR_WANT_X509_LOOKUP or SSL.SSL_ERROR_WANT_CERTIFICATE_VERIFY or
                SSL.SSL_ERROR_WANT_PRIVATE_KEY_OPERATION)
            {
                return NEED_TASK;
            }

            return FailWithAlert("SSL_do_handshake");
        }

        if (SSL.BioLengthNonApplication(_networkBio) > 0)
        {
            return NEED_WRAP;
        }

        // Resumption does not re-request the peer certificate.
        byte[] peer = SSL.GetPeerCertificate(_ssl);
        if (!_clientMode && _clientAuth == ClientAuth.REQUIRE && peer is not { Length: > 0 })
        {
            Shutdown();
            throw new AuthenticationException(
                "client did not present a certificate, but is required to under ClientAuth.REQUIRE");
        }

        _ssl.Session.HandshakeFinished(SSL.GetSessionId(_ssl), SSL.GetCipherForSSL(_ssl), SSL.GetVersion(_ssl),
            peer, SSL.GetPeerCertChain(_ssl), SSL.GetTime(_ssl) * 1000L, _clientMode);
        _session.SetNamedGroup(SSL.GetGroupName(_ssl));
        SelectApplicationProtocol();
        _handshakeState = HandshakeState.FINISHED;
        CalculateMaxWrapOverhead();
        return FINISHED;
    }

    private HandshakeStatus FailWithAlert(string operation)
    {
        _pendingException ??= _ssl.PendingException ?? new AuthenticationException(operation + ": " + SSL.GetLastError());
        SSL.ClearError();
        return HandshakeException();
    }

    private HandshakeStatus HandshakeException()
    {
        // Give wrap a chance to send the alert before freeing the native connection.
        if (SSL.BioLengthNonApplication(_networkBio) > 0 ||
            _wrapSinkLength > 0 && SSL.BioLengthByteBuffer(_networkBio) < _wrapSinkLength)
        {
            return NEED_WRAP;
        }

        var cause = _pendingException ?? _ssl.PendingException;
        Shutdown();
        throw cause as AuthenticationException ?? new AuthenticationException("General OpenSslEngine problem", cause);
    }

    internal int SslPending()
    {
        lock (this)
        {
            return _destroyed || _handshakeState != HandshakeState.FINISHED ? 0 : SSL.SslPending(_ssl);
        }
    }

    internal void CloseInbound()
    {
        lock (this)
        {
            if (_isInboundDone)
            {
                return;
            }

            _isInboundDone = true;
            if (IsOutboundDone())
            {
                Shutdown();
            }

            if (_handshakeState != HandshakeState.NOT_STARTED && !_receivedShutdown)
            {
                throw new AuthenticationException("Inbound closed before receiving peer's close_notify: possible truncation attack?");
            }
        }
    }

    internal void CloseOutbound()
    {
        lock (this)
        {
            if (_outboundClosed)
            {
                return;
            }

            _outboundClosed = true;
            if (_handshakeState == HandshakeState.NOT_STARTED || _destroyed)
            {
                Shutdown();
            }
            else if ((SSL.GetShutdown(_ssl) & SSL.SSL_SENT_SHUTDOWN) == 0)
            {
                DoSSLShutdown();
            }
        }
    }

    private bool DoSSLShutdown()
    {
        if (SSL.IsInInit(_ssl) != 0)
        {
            return false;
        }

        int result = SSL.ShutdownSSL(_ssl);
        if (result < 0)
        {
            if (SSL.GetError(_ssl, result) is SSL.SSL_ERROR_SYSCALL or SSL.SSL_ERROR_SSL)
            {
                Shutdown();
                return false;
            }

            SSL.ClearError();
        }

        return true;
    }

    private EngineResult NewResult(Status status, HandshakeStatus hs, int consumed, int produced)
    {
        if (IsOutboundDone())
        {
            if (IsInboundDone())
            {
                hs = NOT_HANDSHAKING;
                Shutdown();
            }

            return new EngineResult(CLOSED, hs, consumed, produced);
        }

        if (hs == NEED_TASK)
        {
            _needTask = true;
        }

        return new EngineResult(status, hs, consumed, produced);
    }

    internal EngineResult Wrap(ReadOnlySpan<byte> src, Memory<byte> dst)
    {
        return Wrap(src, default, dst);
    }

    internal EngineResult Wrap(ReadOnlyMemory<byte>[] srcs, int offset, int length, Memory<byte> dst)
    {
        ArgumentNullException.ThrowIfNull(srcs);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, srcs.Length);
        return Wrap(default, srcs.AsSpan(offset, length), dst);
    }

    private EngineResult Wrap(ReadOnlySpan<byte> src, ReadOnlySpan<ReadOnlyMemory<byte>> remaining, Memory<byte> dst)
    {
        lock (this)
        {
            if (IsOutboundDone())
            {
                return new EngineResult(CLOSED, _isInboundDone ? NOT_HANDSHAKING : NEED_UNWRAP, 0, 0);
            }

            if (dst.IsEmpty)
            {
                dst = Array.Empty<byte>();
            }

            SSL.BioSetByteBuffer(_networkBio, dst, dst.Length, true);
            _wrapSinkLength = dst.Length;
            try
            {
                if (_outboundClosed)
                {
                    if (dst.Length < _maxWrapOverhead + 2)
                    {
                        return NewResult(BUFFER_OVERFLOW, GetHandshakeStatus(), 0, 0);
                    }

                    int flushed = SSL.BioFlushByteBuffer(_networkBio);
                    if (flushed > 0 && DoSSLShutdown())
                    {
                        return NewResult(OK, NEED_WRAP, 0, dst.Length - SSL.BioLengthByteBuffer(_networkBio));
                    }

                    return NewResult(OK, NOT_HANDSHAKING, 0, flushed);
                }

                bool handshaking = _handshakeState != HandshakeState.FINISHED;
                var hs = NOT_HANDSHAKING;
                if (handshaking)
                {
                    if (_handshakeState == HandshakeState.NOT_STARTED)
                    {
                        _handshakeState = HandshakeState.STARTED_IMPLICITLY;
                    }

                    int flushed = SSL.BioFlushByteBuffer(_networkBio);
                    if ((_pendingException != null || _ssl.PendingException != null) && flushed > 0)
                    {
                        return NewResult(OK, NEED_WRAP, 0, flushed);
                    }

                    hs = Handshake();
                    int produced = dst.Length - SSL.BioLengthByteBuffer(_networkBio);
                    if (hs == NEED_TASK)
                    {
                        return NewResult(OK, hs, 0, produced);
                    }

                    if (produced > 0)
                    {
                        if (hs != FINISHED && (produced == dst.Length || _pendingException != null))
                        {
                            hs = NEED_WRAP;
                        }

                        return NewResult(OK, hs, 0, produced);
                    }

                    if (hs == NEED_UNWRAP)
                    {
                        return NewResult(OK, hs, 0, 0);
                    }
                }

                // Before handshake completion the caller must be able to observe completion
                // before we produce additional records, even outside JDK compatibility mode.
                if (JdkCompatibilityMode || handshaking)
                {
                    int srcsLen = Math.Min(src.Length, MaxPlaintextLength);
                    foreach (var part in remaining)
                    {
                        if (srcsLen == MaxPlaintextLength)
                        {
                            // ReadOnlyMemory is a value type, so no remaining null checks are needed.
                            break;
                        }

                        // Cap each addition before it can overflow.
                        srcsLen += Math.Min(part.Length, MaxPlaintextLength - srcsLen);
                    }

                    if (dst.Length - _maxWrapOverhead < srcsLen)
                    {
                        return NewResult(BUFFER_OVERFLOW, GetHandshakeStatus(), 0, 0);
                    }
                }

                int pending = SSL.BioFlushByteBuffer(_networkBio);
                if (pending > 0)
                {
                    return NewResult(OK, MayFinishHandshake(hs, 0, pending), 0, pending);
                }

                if (_pendingException != null)
                {
                    return NewResult(OK, HandshakeException(), 0, 0);
                }

                int consumed = 0;
                while (!src.IsEmpty || !remaining.IsEmpty)
                {
                    if (src.IsEmpty)
                    {
                        src = remaining[0].Span;
                        remaining = remaining[1..];
                        continue;
                    }

                    int count;
                    if (JdkCompatibilityMode)
                    {
                        count = Math.Min(src.Length, MaxPlaintextLength - consumed);
                    }
                    else
                    {
                        // SSL_write keeps state between calls. Only attempt a write that fits.
                        int available = SSL.BioLengthByteBuffer(_networkBio) - _maxWrapOverhead;
                        if (available <= 0)
                        {
                            return NewResult(BUFFER_OVERFLOW, GetHandshakeStatus(), consumed,
                                dst.Length - SSL.BioLengthByteBuffer(_networkBio));
                        }

                        count = Math.Min(src.Length, available);
                    }

                    int written = SSL.WriteToSSL(_ssl, src, count);
                    if (written <= 0)
                    {
                        int error = SSL.GetError(_ssl, written);
                        int produced = dst.Length - SSL.BioLengthByteBuffer(_networkBio);
                        return error switch
                        {
                            SSL.SSL_ERROR_WANT_READ => NewResult(OK, NEED_UNWRAP, consumed, produced),
                            SSL.SSL_ERROR_WANT_WRITE => NewResult(produced > 0 ? OK : BUFFER_OVERFLOW, NEED_WRAP, consumed, produced),
                            SSL.SSL_ERROR_WANT_X509_LOOKUP or SSL.SSL_ERROR_WANT_CERTIFICATE_VERIFY or
                                SSL.SSL_ERROR_WANT_PRIVATE_KEY_OPERATION =>
                                NewResult(OK, NEED_TASK, consumed, produced),
                            _ => NewResult(OK, FailWithAlert("SSL_write"), consumed, produced)
                        };
                    }

                    consumed += written;
                    // A partial write leaves the rest of this source for the next wrap call.
                    src = default;
                    if (JdkCompatibilityMode || SSL.BioLengthByteBuffer(_networkBio) == 0)
                    {
                        break;
                    }
                }

                return NewResult(OK, hs, consumed, dst.Length - SSL.BioLengthByteBuffer(_networkBio));
            }
            finally
            {
                _wrapSinkLength = -1;
                SSL.BioClearByteBuffer(_networkBio);
            }
        }
    }

    internal EngineResult Unwrap(Memory<byte> src, Span<byte> dst)
    {
        return Unwrap(new ReadOnlySpan<Memory<byte>>(in src), dst, default);
    }

    internal EngineResult Unwrap(Memory<byte>[] srcs, int srcsOffset, int srcsLength,
        Memory<byte>[] dsts, int dstsOffset, int dstsLength)
    {
        ArgumentNullException.ThrowIfNull(srcs);
        ArgumentNullException.ThrowIfNull(dsts);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(srcsOffset, srcs.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(dstsOffset, dsts.Length);
        return Unwrap(srcs.AsSpan(srcsOffset, srcsLength), default, dsts.AsSpan(dstsOffset, dstsLength));
    }

    private EngineResult Unwrap(ReadOnlySpan<Memory<byte>> srcs, Span<byte> dst, ReadOnlySpan<Memory<byte>> dsts)
    {
        long capacity = dst.Length;
        foreach (var part in dsts)
        {
            capacity += part.Length;
        }

        long total = 0;
        foreach (var part in srcs)
        {
            total += part.Length;
        }

        lock (this)
        {
            if (_isInboundDone)
            {
                return new EngineResult(CLOSED, IsOutboundDone() ? NOT_HANDSHAKING : NEED_WRAP, 0, 0);
            }

            bool handshaking = _handshakeState != HandshakeState.FINISHED;
            var hs = NOT_HANDSHAKING;
            if (handshaking)
            {
                if (_handshakeState == HandshakeState.NOT_STARTED)
                {
                    _handshakeState = HandshakeState.STARTED_IMPLICITLY;
                }

                hs = Handshake();
                if (hs is NEED_TASK or NEED_WRAP)
                {
                    return NewResult(OK, hs, 0, 0);
                }
            }

            int length = (int)Math.Min(total, int.MaxValue);
            if (JdkCompatibilityMode || handshaking)
            {
                if (length < SslUtils.SSL_RECORD_HEADER_LENGTH)
                {
                    return NewResultMayFinishHandshake(BUFFER_UNDERFLOW, hs, 0, 0);
                }

                length = SslUtils.GetEncryptedPacketLength(srcs);
                if (length == SslUtils.NOT_ENCRYPTED)
                {
                    throw new NotSslRecordException("not an SSL/TLS record");
                }

                int payload = length - SslUtils.SSL_RECORD_HEADER_LENGTH;
                if (payload > capacity)
                {
                    if (payload > MAX_RECORD_SIZE)
                    {
                        // Fail before asking the caller for a buffer larger than the session can provide.
                        throw new AuthenticationException("Illegal packet length: " + payload + " > " +
                            _session.GetApplicationBufferSize());
                    }

                    // Only the plaintext needs to fit in the destination.
                    if (Math.Min(payload, MaxPlaintextLength) > capacity)
                    {
                        _session.TryExpandApplicationBufferSize(payload);
                        return NewResultMayFinishHandshake(BUFFER_OVERFLOW, hs, 0, 0);
                    }
                }

                if (length < 0 || total < length)
                {
                    return NewResultMayFinishHandshake(BUFFER_UNDERFLOW, hs, 0, 0);
                }
            }
            else if (length == 0 && SslPending() == 0)
            {
                return NewResultMayFinishHandshake(BUFFER_UNDERFLOW, hs, 0, 0);
            }
            else if (capacity == 0)
            {
                return NewResultMayFinishHandshake(BUFFER_OVERFLOW, hs, 0, 0);
            }

            int consumed = 0;
            int produced = 0;
            try
            {
                foreach (var src in srcs)
                {
                    int pending = Math.Min(src.Length, length - consumed);
                    if (pending == 0 && SslPending() == 0)
                    {
                        continue;
                    }

                    SSL.BioSetByteBuffer(_networkBio, src.IsEmpty ? Array.Empty<byte>() : src, pending, false);
                    while (produced < capacity)
                    {
                        if (dst.IsEmpty)
                        {
                            dst = dsts[0].Span;
                            dsts = dsts[1..];
                            continue;
                        }

                        int read = SSL.ReadFromSSL(_ssl, dst, dst.Length);
                        int left = SSL.BioLengthByteBuffer(_networkBio);
                        consumed += pending - left;
                        pending = left;
                        if (read > 0)
                        {
                            produced += read;
                            dst = dst[read..];
                            if (produced == capacity && SslPending() > 0)
                            {
                                return NewResult(BUFFER_OVERFLOW, hs, consumed, produced);
                            }

                            if (pending == 0 && SslPending() == 0)
                            {
                                break;
                            }

                            continue;
                        }

                        int error = SSL.GetError(_ssl, read);
                        if (error is SSL.SSL_ERROR_WANT_READ or SSL.SSL_ERROR_WANT_WRITE)
                        {
                            break;
                        }

                        if (error == SSL.SSL_ERROR_ZERO_RETURN)
                        {
                            CloseAll();
                            return NewResult(CLOSED, GetHandshakeStatus(), consumed, produced);
                        }

                        if (error is SSL.SSL_ERROR_WANT_X509_LOOKUP or SSL.SSL_ERROR_WANT_CERTIFICATE_VERIFY or
                            SSL.SSL_ERROR_WANT_PRIVATE_KEY_OPERATION)
                        {
                            return NewResult(OK, NEED_TASK, consumed, produced);
                        }

                        return NewResult(OK, FailWithAlert("SSL_read"), consumed, produced);
                    }

                    if (consumed == length || produced == capacity || pending != 0)
                    {
                        break;
                    }
                }
            }
            finally
            {
                SSL.BioClearByteBuffer(_networkBio);
                RejectRemoteInitiatedRenegotiation();
            }

            if (!_receivedShutdown && (SSL.GetShutdown(_ssl) & SSL.SSL_RECEIVED_SHUTDOWN) != 0)
            {
                CloseAll();
            }

            return NewResultMayFinishHandshake(_isInboundDone ? CLOSED : OK, hs, consumed, produced);
        }
    }

    private EngineResult NewResultMayFinishHandshake(Status status, HandshakeStatus hs, int consumed, int produced)
    {
        return NewResult(status, MayFinishHandshake(hs, consumed, produced), consumed, produced);
    }

    private HandshakeStatus MayFinishHandshake(HandshakeStatus hs, int consumed, int produced)
    {
        if (hs == NEED_UNWRAP && produced > 0 || hs == NEED_WRAP && consumed > 0)
        {
            return Handshake();
        }

        var status = hs == FINISHED ? FINISHED : GetHandshakeStatus();
        if (status == NOT_HANDSHAKING)
        {
            if (_handshakeState != HandshakeState.FINISHED)
            {
                return Handshake();
            }

            if (!_destroyed && SSL.BioLengthNonApplication(_networkBio) > 0)
            {
                return NEED_WRAP;
            }
        }

        return status;
    }

    private void CloseAll()
    {
        _receivedShutdown = true;
        CloseOutbound();
        CloseInbound();
    }

    private void RejectRemoteInitiatedRenegotiation()
    {
        if (_destroyed || _handshakeState != HandshakeState.FINISHED || IsTLSv13())
        {
            return;
        }

        if (SSL.GetHandshakeCount(_ssl) > (_clientMode ? 2 : 1))
        {
            Shutdown();
            throw new AuthenticationException("remote-initiated renegotiation not allowed");
        }
    }

    internal string[] GetSupportedCipherSuites()
    {
        var suites = new HashSet<string>(OpenSsl.AvailableOpenSslCipherSuites());
        suites.UnionWith(OpenSsl.AvailableJavaCipherSuites());
        return [.. suites];
    }

    internal string[] GetEnabledCipherSuites()
    {
        lock (this)
        {
            if (_destroyed)
            {
                return [];
            }

            bool tls13 = (SSL.GetOptions(_ssl) & SSL.SSL_OP_NO_TLSV1_3) == 0 && OpenSsl.IsTlsv13Supported();
            var enabled = new HashSet<string>();
            foreach (string name in SSL.GetCiphers(_ssl) ?? [])
            {
                string cipher = ToJavaCipherSuite(name, SSL.GetVersion(_ssl)) ?? name;
                if (tls13 || !SslUtils.IsTLSv13Cipher(cipher))
                {
                    enabled.Add(cipher);
                }
            }

            if (tls13)
            {
                enabled.UnionWith(OpenSsl.ExtraSupportedTls13Ciphers);
            }

            return [.. enabled];
        }
    }

    internal static string ToJavaCipherSuite(string cipher, string version)
    {
        if (cipher == null)
        {
            return null;
        }

        string prefix = version is ['T', ..] ? "TLS" : version is ['S', ..] ? "SSL" : "UNKNOWN";
        return CipherSuiteConverter.ToJava(cipher, prefix);
    }

    internal void SetEnabledCipherSuites(string[] cipherSuites)
    {
        ArgumentNullException.ThrowIfNull(cipherSuites);
        var legacy = new StringBuilder();
        var tls13 = new StringBuilder();
        CipherSuiteConverter.ConvertToCipherStrings(cipherSuites, legacy, tls13, false);
        if (!OpenSsl.IsTlsv13Supported() && tls13.Length > 0)
        {
            throw new ArgumentException("TLSv1.3 is not supported", nameof(cipherSuites));
        }

        lock (this)
        {
            _hasTlsv13Cipher = tls13.Length > 0;
            if (_destroyed)
            {
                throw new InvalidOperationException("failed to enable cipher suites: " + legacy);
            }

            SSL.SetCipherSuites(_ssl, legacy.ToString(), false);
            if (OpenSsl.IsTlsv13Supported())
            {
                SSL.SetCipherSuites(_ssl, tls13.ToString(), true);
            }

            // Filter native protocols without changing the caller's configured list.
            var protocols = new HashSet<string>(_enabledProtocols);
            if (legacy.Length == 0)
            {
                protocols.RemoveWhere(protocol => protocol != SslProtocols.TLS_v1_3);
            }

            if (tls13.Length == 0)
            {
                protocols.Remove(SslProtocols.TLS_v1_3);
            }

            SetEnabledProtocols0([.. protocols], !_hasTlsv13Cipher);
        }
    }

    internal string[] GetSupportedProtocols()
    {
        return OpenSsl.UnpackSupportedProtocols();
    }

    internal string[] GetNamedGroups()
    {
        lock (this)
        {
            return (string[])_groups.Clone();
        }
    }

    internal void SetNamedGroups(string[] groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        lock (this)
        {
            if (_destroyed)
            {
                return;
            }

            var converted = new List<string>(groups.Length);
            foreach (string group in groups)
            {
                ArgumentException.ThrowIfNullOrEmpty(group);
                string name = GroupsConverter.ToOpenSsl(group);
                if (converted.Contains(name))
                {
                    throw new ArgumentException("named groups contains a duplicate", nameof(groups));
                }

                converted.Add(name);
            }

            if (!SSL.SetCurvesList(_ssl, converted.ToArray()))
            {
                throw new NotSupportedException("Unsupported named groups: " + SSL.GetLastError());
            }

            _groups = (string[])groups.Clone();
        }
    }

    internal string[] GetEnabledProtocols()
    {
        return (string[])_enabledProtocols.Clone();
    }

    internal void SetEnabledProtocols(string[] protocols)
    {
        ArgumentNullException.ThrowIfNull(protocols);
        lock (this)
        {
            _enabledProtocols = ToEnabledProtocols(protocols);
            SetEnabledProtocols0(protocols, !_hasTlsv13Cipher);
        }
    }

    internal static string[] ToEnabledProtocols(string[] protocols)
    {
        // OpenSSL does not allow explicitly disabling SSLv2Hello.
        var enabled = new HashSet<string> { "SSLv2Hello" };
        enabled.UnionWith(protocols);
        return [.. enabled];
    }

    private static readonly int[] NoProtocols =
    [
        0, SSL.SSL_OP_NO_SSLV3, SSL.SSL_OP_NO_TLSV1, SSL.SSL_OP_NO_TLSV1_1,
        SSL.SSL_OP_NO_TLSV1_2, SSL.SSL_OP_NO_TLSV1_3
    ];

    private void SetEnabledProtocols0(string[] protocols, bool explicitDisableTLSv13)
    {
        int min = NoProtocols.Length;
        int max = 0;
        foreach (string protocol in protocols)
        {
            if (!OpenSsl.IsProtocolSupported(protocol))
            {
                throw new ArgumentException("Protocol " + protocol + " is not supported.");
            }

            int index = protocol switch
            {
                "SSLv3" => 1,
                "TLSv1" => 2,
                "TLSv1.1" => 3,
                SslProtocols.TLS_v1_2 => 4,
                SslProtocols.TLS_v1_3 when !explicitDisableTLSv13 => 5,
                _ => -1
            };
            if (index < 0)
            {
                continue;
            }

            min = Math.Min(min, index);
            max = Math.Max(max, index);
        }

        if (_destroyed)
        {
            throw new InvalidOperationException("failed to enable protocols: " + string.Join(", ", protocols));
        }

        // TLS advertises a contiguous range between the lowest and highest enabled versions.
        int all = 0;
        int excluded = 0;
        for (int i = 0; i < NoProtocols.Length; i++)
        {
            all |= NoProtocols[i];
            if (i < min || i > max)
            {
                excluded |= NoProtocols[i];
            }
        }

        SSL.ClearOptions(_ssl, all);
        SSL.SetOptions(_ssl, excluded);
    }

    internal void SetEnableSessionCreation(bool enabled)
    {
        if (enabled)
        {
            throw new NotSupportedException();
        }
    }

    internal bool GetEnableSessionCreation()
    {
        return false;
    }

    internal void SetUseClientMode(bool clientMode)
    {
        if (clientMode != _clientMode)
        {
            throw new NotSupportedException();
        }
    }

    internal bool GetUseClientMode()
    {
        return _clientMode;
    }

    internal void SetNeedClientAuth(bool value)
    {
        SetClientAuth(value ? ClientAuth.REQUIRE : ClientAuth.NONE);
    }

    internal bool GetNeedClientAuth()
    {
        return _clientAuth == ClientAuth.REQUIRE;
    }

    internal void SetWantClientAuth(bool value)
    {
        SetClientAuth(value ? ClientAuth.OPTIONAL : ClientAuth.NONE);
    }

    internal bool GetWantClientAuth()
    {
        return _clientAuth == ClientAuth.OPTIONAL;
    }

    internal void SetVerify(int verifyMode, int depth)
    {
        lock (this)
        {
            if (!_destroyed)
            {
                SSL.SetVerify(_ssl, verifyMode, depth);
            }
        }
    }

    private void SetClientAuth(ClientAuth mode)
    {
        lock (this)
        {
            if (_clientMode || _clientAuth == mode)
            {
                return;
            }

            if (!_destroyed)
            {
                int level = mode switch
                {
                    ClientAuth.NONE => SSL.SSL_CVERIFY_NONE,
                    ClientAuth.REQUIRE => SSL.SSL_CVERIFY_REQUIRED,
                    ClientAuth.OPTIONAL => SSL.SSL_CVERIFY_OPTIONAL,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode))
                };
                SSL.SetVerify(_ssl, level, 10);
            }

            _clientAuth = mode;
        }
    }

    private void CalculateMaxWrapOverhead()
    {
        _maxWrapOverhead = SSL.GetMaxWrapOverhead(_ssl);
        _maxWrapBufferSize = JdkCompatibilityMode ? MaxEncryptedPacketLength0() : MaxEncryptedPacketLength0() << 4;
    }

    internal int MaxWrapOverhead()
    {
        lock (this)
        {
            return _maxWrapOverhead;
        }
    }

    internal int MaxEncryptedPacketLength()
    {
        lock (this)
        {
            return MaxEncryptedPacketLength0();
        }
    }

    internal int MaxEncryptedPacketLength0()
    {
        return _maxWrapOverhead + MaxPlaintextLength;
    }

    internal int CalculateMaxLengthForWrap(int plaintextLength, int numComponents)
    {
        return (int)Math.Min(_maxWrapBufferSize, plaintextLength + (long)_maxWrapOverhead * numComponents);
    }

    internal int CalculateOutNetBufSize(int plaintextLength, int numComponents)
    {
        return (int)Math.Min(int.MaxValue, plaintextLength + (long)_maxWrapOverhead * numComponents);
    }
}
