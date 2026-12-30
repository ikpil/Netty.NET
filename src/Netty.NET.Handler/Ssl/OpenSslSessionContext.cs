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
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal abstract class OpenSslSessionContext
{
    private readonly SSLContext _ctx;
    private readonly OpenSslKeyMaterialProvider _provider;
    private readonly int _mask;
    private int _sessionCacheSize;
    private int _sessionTimeout = 300;

    protected OpenSslSessionContext(ReferenceCountedOpenSslContext context, OpenSslKeyMaterialProvider provider, int mask)
    {
        _ctx = context.Ctx;
        _provider = provider;
        _mask = mask;
        int size = SystemPropertyUtil.GetInt("javax.net.ssl.sessionCacheSize", 20480);
        _sessionCacheSize = size >= 0 ? size : 20480;
    }

    internal void SetSessionCacheEnabled(bool enabled)
    {
        int mode = enabled
            ? _mask | SSL.SSL_SESS_CACHE_NO_INTERNAL_LOOKUP | SSL.SSL_SESS_CACHE_NO_INTERNAL_STORE
            : SSL.SSL_SESS_CACHE_OFF;
        SSLContext.SetSessionCacheMode(_ctx, mode);
    }

    internal bool IsSessionCacheEnabled()
    {
        return (SSLContext.GetSessionCacheMode(_ctx) & _mask) != 0;
    }

    internal void SetSessionCacheSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        _sessionCacheSize = size;
    }

    internal int GetSessionCacheSize()
    {
        return _sessionCacheSize;
    }

    internal void SetSessionTimeout(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        SSLContext.SetSessionCacheTimeout(_ctx, seconds);
        _sessionTimeout = seconds;
    }

    internal int GetSessionTimeout()
    {
        return _sessionTimeout;
    }

    internal void SetTicketKeys()
    {
        SSLContext.ClearOptions(_ctx, SSL.SSL_OP_NO_TICKET);
    }

    internal void Destroy()
    {
        _provider?.Destroy();
    }
}
