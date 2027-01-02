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
using System.Security.Authentication;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslRenegotiateTest : RenegotiateTest
{
    protected override SslProvider ServerSslProvider()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        return SslProvider.OPENSSL;
    }

    protected override void VerifyResult(AtomicReference<Exception> error)
    {
        Assert.IsAssignableFrom<AuthenticationException>(error.Get());
    }
}
