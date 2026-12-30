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
using System.Globalization;
using System.Security.Authentication;
using static Netty.NET.Handler.Ssl.SslHandler;
using static Netty.NET.Handler.Ssl.SslHandler.HandshakeStatus;
using static Netty.NET.Handler.Ssl.SslHandler.Status;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class ReferenceCountedOpenSslEngine : AbstractReferenceCounted
{
    private const int MaxPlaintextLength = 16384;
    private static readonly ResourceLeakDetector<ReferenceCountedOpenSslEngine> LeakDetector =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<ReferenceCountedOpenSslEngine>(
            typeof(ReferenceCountedOpenSslEngine));

    private readonly IResourceLeakTracker<ReferenceCountedOpenSslEngine> _leak;
    private readonly ReferenceCountedOpenSslContext _parentContext;
    private readonly bool _clientMode;
    private readonly SSL.Connection _ssl;
    private readonly ByteBufferBio _networkBio;
    private volatile ClientAuth _clientAuth;
    private bool _destroyed;
    private bool _isInboundDone;
    private bool _outboundClosed;
    private int _maxWrapOverhead;
    private int _maxWrapBufferSize;

    internal IByteBufAllocator Alloc { get; }
    internal bool JdkCompatibilityMode { get; }

    internal ReferenceCountedOpenSslEngine(ReferenceCountedOpenSslContext context, IByteBufAllocator alloc,
        string peerHost, int peerPort, bool jdkCompatibilityMode, bool leakDetection)
    {
        OpenSsl.EnsureAvailability();
        Alloc = alloc ?? throw new ArgumentNullException(nameof(alloc));
        JdkCompatibilityMode = jdkCompatibilityMode;
        _clientMode = context.IsClient();
        _parentContext = context;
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

            _networkBio = SSL.BioNewByteBuffer(_ssl, context.GetBioNonApplicationBufferSize());
            SetClientAuth(context is ReferenceCountedOpenSslServerContext server ? server.ClientAuthMode : ClientAuth.NONE);
            if (_clientMode && SslUtils.IsValidHostNameForSNI(peerHost) && IsValidHostNameForSNI(peerHost))
            {
                SSL.SetTlsExtHostName(_ssl, peerHost);
            }

            if (context.HasTlsv13Cipher && SystemPropertyUtil.GetBoolean(_clientMode
                    ? "jdk.tls.client.enableSessionTicketExtension" : "jdk.tls.server.enableSessionTicketExtension", true))
            {
                SSL.ClearOptions(_ssl, SSL.SSL_OP_NO_TICKET);
            }

            CalculateMaxWrapOverhead();
            _leak = leakDetection ? LeakDetector.Track(this) : null;
        }
        catch
        {
            _ssl?.Dispose();
            context.Release();
            throw;
        }
    }

    private static bool IsValidHostNameForSNI(string hostname)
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
                SSL.FreeSSL(_ssl);
                _isInboundDone = _outboundClosed = true;
            }

            SSL.ClearError();
        }
    }

    internal OpenSslInternalSession GetSession()
    {
        return _ssl.Session;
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

    internal OpenSslInternalSession GetHandshakeSession()
    {
        lock (this)
        {
            return _handshakeState is HandshakeState.STARTED_EXPLICITLY or HandshakeState.STARTED_IMPLICITLY
                ? GetSession() : null;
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

    internal Action GetDelegatedTask()
    {
        lock (this)
        {
            var task = _destroyed ? null : SSL.GetTask(_ssl);
            return task == null ? null : () => RunAndResetNeedTask(task);
        }
    }

    private void RunAndResetNeedTask(SSLTask task)
    {
        lock (this)
        {
            try
            {
                if (_destroyed)
                {
                    return;
                }

                task.Run();
                if (_handshakeState != HandshakeState.FINISHED && !_destroyed && SSL.DoHandshake(_ssl) <= 0)
                {
                    SSL.ClearError();
                }
            }
            finally
            {
                _needTask = false;
            }
        }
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

            if (error == SSL.SSL_ERROR_WANT_X509_LOOKUP)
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

        GetSession().HandshakeFinished(SSL.GetSessionId(_ssl), SSL.GetCipherForSSL(_ssl), SSL.GetVersion(_ssl),
            peer, SSL.GetPeerCertChain(_ssl), SSL.GetTime(_ssl) * 1000L, _clientMode);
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

                int length = Math.Min(src.Length, MaxPlaintextLength);
                if ((JdkCompatibilityMode || handshaking) && dst.Length - _maxWrapOverhead < length)
                {
                    return NewResult(BUFFER_OVERFLOW, GetHandshakeStatus(), 0, 0);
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
                while (consumed < src.Length)
                {
                    int available = SSL.BioLengthByteBuffer(_networkBio) - _maxWrapOverhead;
                    if (available <= 0)
                    {
                        return NewResult(BUFFER_OVERFLOW, GetHandshakeStatus(), consumed,
                            dst.Length - SSL.BioLengthByteBuffer(_networkBio));
                    }

                    int count = Math.Min(Math.Min(src.Length - consumed, MaxPlaintextLength), available);
                    int written = SSL.WriteToSSL(_ssl, src.Slice(consumed), count);
                    if (written <= 0)
                    {
                        int error = SSL.GetError(_ssl, written);
                        int produced = dst.Length - SSL.BioLengthByteBuffer(_networkBio);
                        return error switch
                        {
                            SSL.SSL_ERROR_WANT_READ => NewResult(OK, NEED_UNWRAP, consumed, produced),
                            SSL.SSL_ERROR_WANT_WRITE => NewResult(produced > 0 ? OK : BUFFER_OVERFLOW, NEED_WRAP, consumed, produced),
                            SSL.SSL_ERROR_WANT_X509_LOOKUP => NewResult(OK, NEED_TASK, consumed, produced),
                            _ => NewResult(OK, FailWithAlert("SSL_write"), consumed, produced)
                        };
                    }

                    consumed += written;
                    if (JdkCompatibilityMode || handshaking)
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

            int length = src.Length;
            if (JdkCompatibilityMode || handshaking)
            {
                if (length < SslUtils.SSL_RECORD_HEADER_LENGTH)
                {
                    return NewResult(BUFFER_UNDERFLOW, hs, 0, 0);
                }

                length = SslUtils.GetEncryptedPacketLength(src.Span);
                if (length == SslUtils.NOT_ENCRYPTED)
                {
                    throw new NotSslRecordException("not an SSL/TLS record");
                }

                int payload = length - SslUtils.SSL_RECORD_HEADER_LENGTH;
                if (payload > dst.Length && payload > MAX_RECORD_SIZE)
                {
                    throw new AuthenticationException("Illegal packet length: " + payload);
                }

                if (Math.Min(payload, MaxPlaintextLength) > dst.Length)
                {
                    return NewResult(BUFFER_OVERFLOW, hs, 0, 0);
                }

                if (length < 0 || src.Length < length)
                {
                    return NewResult(BUFFER_UNDERFLOW, hs, 0, 0);
                }
            }
            else if (length == 0 && SslPending() == 0)
            {
                return NewResult(BUFFER_UNDERFLOW, hs, 0, 0);
            }
            else if (dst.IsEmpty)
            {
                return NewResult(BUFFER_OVERFLOW, hs, 0, 0);
            }

            SSL.BioSetByteBuffer(_networkBio, src.IsEmpty ? Array.Empty<byte>() : src, length, false);
            int consumed = 0;
            int produced = 0;
            try
            {
                while (produced < dst.Length)
                {
                    int read = SSL.ReadFromSSL(_ssl, dst.Slice(produced), dst.Length - produced);
                    consumed = length - SSL.BioLengthByteBuffer(_networkBio);
                    if (read > 0)
                    {
                        produced += read;
                        if (produced == dst.Length && SslPending() > 0)
                        {
                            return NewResult(BUFFER_OVERFLOW, hs, consumed, produced);
                        }

                        if (consumed == length && SslPending() == 0)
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

                    if (error == SSL.SSL_ERROR_WANT_X509_LOOKUP)
                    {
                        return NewResult(OK, NEED_TASK, consumed, produced);
                    }

                    return NewResult(OK, FailWithAlert("SSL_read"), consumed, produced);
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

            return NewResult(_isInboundDone ? CLOSED : OK, MayFinishHandshake(hs, consumed, produced),
                consumed, produced);
        }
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
