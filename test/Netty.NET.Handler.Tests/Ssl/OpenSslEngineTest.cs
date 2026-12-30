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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public abstract class OpenSslEngineTest
{
    [Fact]
    public void TestEnabledProtocolsAreNotSharedBetweenEngines()
    {
        Assert.SkipUnless(OpenSsl.IsTlsv13Supported(), "TLSv1.3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            protocols: ["TLSv1.3", "TLSv1.2", "TLSv1.3"]);
        ReferenceCountedOpenSslEngine first = null;
        ReferenceCountedOpenSslEngine second = null;
        try
        {
            first = context.NewEngine(UnpooledByteBufAllocator.Default);
            second = context.NewEngine(UnpooledByteBufAllocator.Default);
            string[] contextProtocols = ["SSLv2Hello", "TLSv1.3", "TLSv1.2"];
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            Array.Fill(first.GetEnabledProtocols(), "modified");
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            first.SetEnabledProtocols(["TLSv1.2", "TLSv1.2"]);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            var third = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Assert.Equal(contextProtocols, third.GetEnabledProtocols());
            }
            finally
            {
                third.Release();
            }
        }
        finally
        {
            first?.Release();
            second?.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2")]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3")]
    public void TestEnablingAnAlreadyDisabledSslProtocol(string cipher, string protocol)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            ciphers: [cipher], protocols: [protocol]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            engine.SetEnabledProtocols([]);
            Assert.Equal(new[] { "SSLv2Hello" }, engine.GetEnabledProtocols());
            engine.SetEnabledProtocols(["TLSv1.2"]);
            var enabled = engine.GetEnabledProtocols();
            Assert.Equal(2, enabled.Length);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, enabled);
        }
        finally
        {
            engine.CloseInbound();
            engine.CloseOutbound();
            engine.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }
}
