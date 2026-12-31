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
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal abstract class OpenSslSessionContext
{
    private readonly SSLContext _ctx;
    internal OpenSslKeyMaterialProvider KeyMaterialProvider { get; }
    private readonly int _mask;
    private readonly OpenSslSessionCache _sessionCache;
    private readonly ReferenceCountedOpenSslContext _context;

    protected OpenSslSessionContext(ReferenceCountedOpenSslContext context, OpenSslKeyMaterialProvider provider, int mask,
        OpenSslSessionCache cache)
    {
        _ctx = context.Ctx;
        KeyMaterialProvider = provider;
        _mask = mask;
        _context = context;
        _sessionCache = cache;
        SSLContext.SetSSLSessionCache(_ctx, cache);
    }

    internal void SetSessionCacheEnabled(bool enabled)
    {
        int mode = enabled
            ? _mask | SSL.SSL_SESS_CACHE_NO_INTERNAL_LOOKUP | SSL.SSL_SESS_CACHE_NO_INTERNAL_STORE
            : SSL.SSL_SESS_CACHE_OFF;
        _context.CtxLock.EnterWriteLock();
        try
        {
            SSLContext.SetSessionCacheMode(_ctx, mode);
            if (!enabled)
            {
                _sessionCache.Clear();
            }
        }
        finally
        {
            _context.CtxLock.ExitWriteLock();
        }
    }

    internal bool IsSessionCacheEnabled()
    {
        _context.CtxLock.EnterReadLock();
        try
        {
            return (SSLContext.GetSessionCacheMode(_ctx) & _mask) != 0;
        }
        finally
        {
            _context.CtxLock.ExitReadLock();
        }
    }

    internal void SetSessionCacheSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        _sessionCache.SetSessionCacheSize(size);
    }

    internal int GetSessionCacheSize()
    {
        return _sessionCache.GetSessionCacheSize();
    }

    internal void SetSessionTimeout(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        _context.CtxLock.EnterWriteLock();
        try
        {
            SSLContext.SetSessionCacheTimeout(_ctx, seconds);
            _sessionCache.SetSessionTimeout(seconds);
        }
        finally
        {
            _context.CtxLock.ExitWriteLock();
        }
    }

    internal int GetSessionTimeout()
    {
        return _sessionCache.GetSessionTimeout();
    }

    internal void SetTicketKeys()
    {
        SSLContext.ClearOptions(_ctx, SSL.SSL_OP_NO_TICKET);
    }

    internal List<OpenSslSessionId> GetIds()
    {
        return _sessionCache.GetIds();
    }

    internal OpenSslSessionCache.NativeSslSession GetSession(byte[] id)
    {
        return _sessionCache.GetSession(new OpenSslSessionId(id));
    }

    internal void RemoveFromCache(OpenSslSessionId id)
    {
        _sessionCache.RemoveSessionWithId(id);
    }

    internal bool IsInCache(OpenSslSessionId id)
    {
        return _sessionCache.ContainsSessionWithId(id);
    }

    internal bool SetSessionFromCache(SSL.Connection ssl, OpenSslInternalSession session, string host, int port)
    {
        return _sessionCache.SetSession(ssl, session, host, port);
    }

    internal void Destroy()
    {
        KeyMaterialProvider?.Destroy();
        _sessionCache.Clear();
    }
}
