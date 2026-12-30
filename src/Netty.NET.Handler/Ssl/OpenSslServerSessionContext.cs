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

using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslServerSessionContext : OpenSslSessionContext
{
    private readonly ReferenceCountedOpenSslContext _context;

    internal OpenSslServerSessionContext(ReferenceCountedOpenSslContext context, OpenSslKeyMaterialProvider provider)
        : base(context, provider, SSL.SSL_SESS_CACHE_SERVER, new OpenSslSessionCache(context.Ctx.State.Engines))
    {
        _context = context;
    }

    internal bool SetSessionIdContext(byte[] sidCtx)
    {
        _context.CtxLock.EnterWriteLock();
        try
        {
            return SSLContext.SetSessionIdContext(_context.Ctx, sidCtx);
        }
        finally
        {
            _context.CtxLock.ExitWriteLock();
        }
    }
}
