/*
 * Copyright 2026 The Netty Project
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

using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class GroupsConverterTest
{
    [Theory]
    [InlineData("secp224r1", "P-224")]
    [InlineData("prime256v1", "P-256")]
    [InlineData("secp256r1", "P-256")]
    [InlineData("secp384r1", "P-384")]
    [InlineData("secp521r1", "P-521")]
    [InlineData("x25519", "X25519")]
    [InlineData("x448", "X448")]
    [InlineData("x25519mlkem768", "X25519MLKEM768")]
    // Earlier releases shipped this misspelled alias.
    [InlineData("x25519mlkem786", "X25519MLKEM768")]
    public void ConvertsJavaNamesToOpenSslNames(string javaName, string expectedOpenSslName)
    {
        Assert.Equal(expectedOpenSslName, GroupsConverter.ToOpenSsl(javaName));
    }

    [Fact]
    public void UnknownAndAlreadyConvertedNamesArePassedThrough()
    {
        Assert.Equal("X25519MLKEM768", GroupsConverter.ToOpenSsl("X25519MLKEM768"));
        Assert.Equal("X25519", GroupsConverter.ToOpenSsl("X25519"));
        Assert.Equal("unknown", GroupsConverter.ToOpenSsl("unknown"));
    }
}
