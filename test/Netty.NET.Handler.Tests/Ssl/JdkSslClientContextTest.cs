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

using System.IO;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Util;

namespace Netty.NET.Handler.Tests.Ssl;

// A null X509ChainPolicy uses system trust, matching JSSE's null trust manager array (Netty #14488).
public class JdkSslClientContextTest : SslContextTest
{
    [Fact]
    public void TestContextBuildsWithDefaultTrustManager()
    {
        SslContext context = SslContextBuilder.ForClient()
                .SslProvider(SslProvider.JDK)
                .TrustManager((X509ChainPolicy) null)
                .Build();

        Assert.NotNull(context);
    }

    protected override SslContext NewSslContext(FileInfo crtFile, FileInfo keyFile, string pass)
    {
        return SslContextBuilder.ForClient()
                .SslProvider(SslProvider.JDK)
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .KeyManager(crtFile, keyFile, pass)
                .ApplicationProtocolConfig(ApplicationProtocolConfig.DISABLED)
                .Build();
    }
}
