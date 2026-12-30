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
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class ReferenceCountedOpenSslEngineTest
{
    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void TestNotLeakOnException(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        try
        {
            Assert.Throws<ArgumentNullException>(() => context.NewEngine(null));
            Assert.Equal(1, context.RefCnt());
        }
        finally
        {
            Assert.True(context.Release());
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void ParentContextIsRetainedByChildEngines(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        Assert.Equal(2, context.RefCnt());
        context.Release();
        Assert.Equal(1, context.RefCnt());
        engine.Release();
        Assert.Equal(0, context.RefCnt());
    }

    [Fact]
    public void ShutdownDoesNotReleaseParentUntilDeallocation()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext();
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default, "www.example.com", 443);
        var engines = context.Ctx.State.Engines;
        var pointer = engine.SslPointer();
        Assert.NotNull(engines.Get(pointer));
        Assert.False(context.Release());
        engine.Retain();
        engine.Shutdown();
        Assert.Null(engines.Get(pointer));
        Assert.Equal(IntPtr.Zero, engine.SslPointer());
        Assert.True(engine.IsInboundDone());
        Assert.True(engine.IsOutboundDone());
        Assert.False(engine.Release());
        Assert.Equal(1, context.RefCnt());
        Assert.True(engine.Release());
        Assert.Equal(0, context.RefCnt());
    }
}
