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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Handler.Ssl;
using SSLEngineTestParam = Netty.NET.Handler.Tests.Ssl.SSLEngineTest.SSLEngineTestParam;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslJdkSslEngineInteroptTest
{
    public static TheoryData<SSLEngineTestParam> NewTestParams()
    {
        var data = new TheoryData<SSLEngineTestParam>();
        foreach (var row in OpenSslEngineTest.NewTestParams())
        {
            if (row.Data.Combo() != SSLEngineTest.ProtocolCipherCombo.Tlsv13()
                || SslProvider.IsTlsv13Supported(SslProvider.JDK))
            {
                data.Add(row.Data);
            }
        }

        return data;
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesSNIHostname(SSLEngineTestParam param)
    {
        return VerifyHostname(param, SslProvider.OPENSSL, SslProvider.JDK, true, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesHostname(SSLEngineTestParam param)
    {
        return VerifyHostname(param, SslProvider.OPENSSL, SslProvider.JDK, false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCASucceedWithOptionalClientAuth(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestMutualAuthInvalidIntermediateCASucceedWithOptionalClientAuth(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCAFailWithOptionalClientAuth(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestMutualAuthInvalidIntermediateCAFailWithOptionalClientAuth(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCAFailWithRequiredClientAuth(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestMutualAuthInvalidIntermediateCAFailWithRequiredClientAuth(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestRSASSAPSS(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestRSASSAPSS(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeKeyManagerFactoryMutualAuth(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestSessionAfterHandshakeKeyManagerFactoryMutualAuth(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithKeyManager(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestSessionLocalWhenNonMutualWithKeyManager(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithoutKeyManager(SSLEngineTestParam param)
    {
        return RunTest(SslProvider.OPENSSL, SslProvider.JDK,
            fixture => fixture.TestSessionLocalWhenNonMutualWithoutKeyManager(param), TestContext.Current.CancellationToken);
    }

    internal static async Task VerifyHostname(SSLEngineTestParam param, SslProvider client, SslProvider server, bool useSni,
        CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        await using var fixture = new ProviderTest(client, server);
        await fixture.InitializeAsync();
        await fixture.VerifyHostnameWithTrustManager(param, useSni, cancellationToken);
    }

    internal static async Task RunTest(SslProvider client, SslProvider server, Func<SSLEngineTest, Task> test,
        CancellationToken token)
    {
        Assert.SkipUnless(OpenSsl.SupportsKeyManagerFactory(), "OpenSSL key manager factory unavailable.");
        await using var fixture = new ProviderTest(client, server);
        await fixture.InitializeAsync();
        token.ThrowIfCancellationRequested();
        await test(fixture);
    }

    // Reuse the provider-independent assertions without discovering every inherited JSSE test.
    private sealed class ProviderTest(SslProvider client, SslProvider server) : SSLEngineTest
    {
        protected override SslProvider SslClientProvider()
        {
            return client;
        }

        protected override SslProvider SslServerProvider()
        {
            return server;
        }

        protected override bool MySetupMutualAuthServerIsValidServerException(Exception cause)
        {
            return base.MySetupMutualAuthServerIsValidServerException(cause)
                || (server == SslProvider.JDK && CausedBySSLException(cause));
        }

        protected override bool MySetupMutualAuthServerIsValidClientException(Exception cause)
        {
            return base.MySetupMutualAuthServerIsValidClientException(cause)
                || (client == SslProvider.JDK && CausedBySSLException(cause));
        }

        protected override SslContext WrapContext(SSLEngineTestParam param, SslContext context)
        {
            return context is ReferenceCountedOpenSslContext
                ? OpenSslEngineTestParam.WrapContext(param, context)
                : context;
        }
    }
}
