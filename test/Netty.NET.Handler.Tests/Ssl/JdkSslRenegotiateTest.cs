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
using System.Threading.Tasks;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class JdkSslRenegotiateTest : RenegotiateTest
{

    protected override SslProvider ServerSslProvider()
    {
        return SslProvider.JDK;
    }

    [Fact(Timeout = 30000, SkipUnless = nameof(IsMacOS), Skip = "SecureTransport is specific to macOS.")]
    public Task TestMacOSRejectsServerRenegotiationAfterInitialHandshake()
    {
        return RunServerRenegotiation(error => Assert.IsType<PlatformNotSupportedException>(error.Get()),
                TestContext.Current.CancellationToken);
    }
}
