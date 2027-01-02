/*
 * Copyright 2017 The Netty Project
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
using System.Reflection;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslCertificateExceptionTest
{
    [Fact]
    public void TestValidErrorCode()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        foreach (var field in typeof(CertificateVerifier).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType == typeof(int))
            {
                int errorCode = (int)field.GetValue(null);
                var exception = new OpenSslCertificateException(errorCode);
                Assert.Equal(errorCode, exception.ErrorCode());
            }
        }
    }

    [Fact]
    public void TestNonValidErrorCode()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        Assert.Throws<ArgumentException>(() => new OpenSslCertificateException(int.MinValue));
    }

    [Fact]
    public void TestCanBeInstancedWhenOpenSslIsNotAvailable()
    {
        new OpenSslCertificateException(0);
    }
}
