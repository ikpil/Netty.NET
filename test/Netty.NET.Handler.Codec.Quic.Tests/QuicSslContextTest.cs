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

using System;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Util;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class QuicSslContextTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestBuilderRejectsNegativeSessionSettings(bool server)
    {
        QuicSslContextBuilder builder = server
                ? QuicSslContextBuilder.ForServer((_, _) => null, null)
                : QuicSslContextBuilder.ForClient();

        Assert.Throws<ArgumentException>(() => builder.SessionCacheSize(-1));
        Assert.Throws<ArgumentException>(() => builder.SessionTimeout(-1));
    }

    [Theory]
    [InlineData("HTTPS", false)]
    [InlineData(null, true)]
    public void TestClientEndpointIdentificationAlgorithm(string algorithm, bool acceptsNameMismatch)
    {
        QuicSslContext context = QuicSslContextBuilder.ForClient()
                .EndpointIdentificationAlgorithm(algorithm)
                .Build();
        const string Hostname = "quic.netty.io";
        SslClientAuthenticationOptions options = context.NewEngine(null, Hostname, 443)
                .ClientAuthenticationOptions();
        Assert.Equal(Hostname, options.TargetHost);

        X509Certificate2 certificate = QuicTestUtils.SELF_SIGNED_CERTIFICATE.Certificate();
        RemoteCertificateValidationCallback validate = options.RemoteCertificateValidationCallback;
        Assert.True(validate(this, certificate, null, SslPolicyErrors.None));
        Assert.Equal(acceptsNameMismatch,
                validate(this, certificate, null, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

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
