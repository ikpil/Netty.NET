/*
 * Copyright 2017 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */
using System.Reflection;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl.Tcnative;

public class CertificateVerifierTest
{
    [Fact]
    public void TestValidErrorCode()
    {
        FieldInfo[] fields = typeof(CertificateVerifier).GetFields(BindingFlags.Public | BindingFlags.Static);
        Assert.NotEmpty(fields);

        foreach (FieldInfo field in fields)
        {
            int errorCode = (int)field.GetValue(null);
            Assert.True(CertificateVerifier.IsValid(errorCode), $"errorCode '{errorCode}' must be valid");
        }
    }

    [Fact]
    public void TestNonValidErrorCode()
    {
        Assert.False(CertificateVerifier.IsValid(int.MinValue));
    }
}
