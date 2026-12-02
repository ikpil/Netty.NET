/*
 * Copyright 2021 The Netty Project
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

using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Util;

namespace Netty.NET.Handler.Codec.Quic.Tests;

// System.Net.Quic does not expose the session cache settings covered by this fixture.
public class QuicSslContextTest
{
    [Fact]
    public void TestBuilderAcceptsNullTrustAndKeyManagerFactory()
    {
        Assert.Null(Record.Exception(() => QuicSslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .TrustManager((X509ChainPolicy) null)
                .KeyManager((SslStreamCertificateContext) null, null)
                .KeyManager((SslStreamCertificateContext) null, "password")));
    }
}
