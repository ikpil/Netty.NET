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
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslEngineMapTest
{
    [Fact]
    public void RemoveBeforeFreeSsl()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using var ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using var other = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using var engine = SSL.NewSSL(ctx, false);
        var engines = ctx.State.Engines;
        IntPtr ssl = engine.DangerousGetHandle();
        Assert.Same(engine, engines.Get(ssl));
        Assert.Null(other.State.Engines.Get(ssl));

        ctx.Dispose();
        Assert.False(ctx.IsClosed);
        SSL.FreeSSL(engine);
        Assert.Null(engines.Get(ssl));
        Assert.True(ctx.IsClosed);
        GC.KeepAlive(engine);
    }

    [Fact(Timeout = 30000)]
    public async Task LeakedEngineIsReclaimedWhileContextAlive()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");

        var ctx = new OpenSslContextLifecycleTest.Context(SSL.SSL_MODE_CLIENT);
        var handle = ctx.Handle;
        try
        {
            var leaked = LeakEngine(ctx);
            while (ctx.RefCnt() != 1)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Equal(1, ctx.RefCnt());
            Assert.False(leaked.IsAlive);
            Assert.False(handle.IsClosed);
        }
        finally
        {
            ctx.Release();
        }

        Assert.True(handle.IsClosed);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LeakEngine(OpenSslContextLifecycleTest.Context ctx)
    {
        var engine = ctx.NewConnection();
        Assert.Equal(2, ctx.RefCnt());
        Assert.Same(engine, ctx.Handle.State.Engines.Get(engine.DangerousGetHandle()));
        return new WeakReference(engine);
    }
}
