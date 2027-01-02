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

public class JdkOpenSslEngineInteroptTest
{
    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestRSASSAPSS(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.RunTest(SslProvider.JDK, SslProvider.OPENSSL,
            fixture => fixture.TestRSASSAPSS(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesHostname(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.VerifyHostname(param, SslProvider.JDK, SslProvider.OPENSSL, false,
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesSNIHostname(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.VerifyHostname(param, SslProvider.JDK, SslProvider.OPENSSL, true,
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeKeyManagerFactoryMutualAuth(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.RunTest(SslProvider.JDK, SslProvider.OPENSSL,
            fixture => fixture.TestSessionAfterHandshakeKeyManagerFactoryMutualAuth(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeKeyManagerFactory(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.RunTest(SslProvider.JDK, SslProvider.OPENSSL,
            fixture => fixture.TestSessionAfterHandshakeKeyManagerFactory(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithKeyManager(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.RunTest(SslProvider.JDK, SslProvider.OPENSSL,
            fixture => fixture.TestSessionLocalWhenNonMutualWithKeyManager(param), TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithoutKeyManager(SSLEngineTestParam param)
    {
        return OpenSslJdkSslEngineInteroptTest.RunTest(SslProvider.JDK, SslProvider.OPENSSL,
            fixture => fixture.TestSessionLocalWhenNonMutualWithoutKeyManager(param), TestContext.Current.CancellationToken);
    }

    public static TheoryData<SSLEngineTestParam> NewTestParams()
    {
        return OpenSslJdkSslEngineInteroptTest.NewTestParams();
    }
}
