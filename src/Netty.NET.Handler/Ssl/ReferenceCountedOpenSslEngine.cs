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
