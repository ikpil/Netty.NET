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
using System.Security.Authentication;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslTest
{
    [Fact]
    public void DefaultProvider()
    {
        var expected = OpenSsl.IsAvailable() ? SslProvider.OPENSSL : SslProvider.JDK;
        Assert.Same(expected, SslContext.DefaultClientProvider());
        Assert.Same(expected, SslContext.DefaultServerProvider());
    }

    [Fact]
    public void IsOptionSupported()
    {
        Assert.False(SslProvider.IsOptionSupported(SslProvider.JDK, OpenSslContextOption.USE_TASKS));
        Assert.False(SslProvider.IsOptionSupported(SslProvider.JDK, OpenSslContextOption.TLS_FALSE_START));
        Assert.False(SslProvider.IsOptionSupported(SslProvider.JDK, OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS));

        foreach (var provider in new[] { SslProvider.OPENSSL, SslProvider.OPENSSL_REFCNT })
        {
            Assert.Equal(OpenSsl.IsAvailable(), SslProvider.IsOptionSupported(provider, OpenSslContextOption.USE_TASKS));
            Assert.Equal(OpenSsl.IsBoringSSL(),
                SslProvider.IsOptionSupported(provider, OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES));
            Assert.Equal(OpenSsl.IsBoringSSL(),
                SslProvider.IsOptionSupported(provider, OpenSslContextOption.TLS_FALSE_START));
            Assert.Equal(OpenSsl.IsBoringSSL(),
                SslProvider.IsOptionSupported(provider, OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS));
            Assert.False(SslProvider.IsOptionSupported(provider, OpenSslContextOption.GROUPS));
        }
    }

    [Fact]
    public void AvailabilityAndVersion()
    {
        if (SystemPropertyUtil.GetBoolean("io.netty.handler.ssl.noOpenSsl", false))
        {
            Assert.IsType<NotSupportedException>(OpenSsl.UnavailabilityCause());
        }
        else if (LibSsl.IsLoaded() && SystemPropertyUtil.Get("io.netty.handler.ssl.openssl.engine") == null)
        {
            OpenSsl.EnsureAvailability();
            Assert.True(OpenSsl.IsAvailable());
            Assert.Null(OpenSsl.UnavailabilityCause());
            Assert.Equal(SSL.Version(), OpenSsl.Version());
            Assert.Equal(SSL.VersionString(), OpenSsl.VersionString());
            Assert.NotEmpty(OpenSsl.AvailableOpenSslCipherSuites());
            Assert.NotEmpty(OpenSsl.AvailableJavaCipherSuites());
            Assert.NotEmpty(OpenSsl.DefaultCiphers);
            Assert.All(OpenSsl.DefaultCiphers, name => Assert.True(OpenSsl.IsCipherSuiteAvailable(name), name));
            return;
        }

        Assert.False(OpenSsl.IsAvailable());
        Assert.NotNull(OpenSsl.UnavailabilityCause());
        var error = Assert.Throws<DllNotFoundException>(OpenSsl.EnsureAvailability);
        Assert.Same(OpenSsl.UnavailabilityCause(), error.InnerException);
        Assert.Equal(-1, OpenSsl.Version());
        Assert.Null(OpenSsl.VersionString());
        Assert.Empty(OpenSsl.AvailableOpenSslCipherSuites());
        Assert.Empty(OpenSsl.AvailableJavaCipherSuites());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContextGroupsKeepFirstOccurrenceAfterConversion(bool referenceCounted)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var provider = referenceCounted ? SslProvider.OPENSSL_REFCNT : SslProvider.OPENSSL;
        string[] groups = ["secp256r1", "x25519", "prime256v1", "X25519"];
        var context = (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
                .SslProvider(provider).Option(OpenSslContextOption.GROUPS, groups).Build();
        try
        {
            groups[0] = "secp384r1";
            Assert.Equal(new[] { "P-256", "X25519" }, context.Groups);
        }
        finally
        {
            context.Release();
        }
    }

    [Fact]
    public void EngineGroupsOverrideOnlyTheCurrentConnection()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var context = (ReferenceCountedOpenSslContext)SslContextBuilder.ForClient()
                .SslProvider(SslProvider.OPENSSL_REFCNT).Option(OpenSslContextOption.GROUPS, ["x25519"]).Build();
        try
        {
            var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Assert.Equal(new[] { "X25519" }, engine.GetNamedGroups());
                string[] groups = ["secp256r1"];
                engine.SetNamedGroups(groups);
                groups[0] = "secp384r1";
                engine.GetNamedGroups()[0] = "secp521r1";
                Assert.Throws<ArgumentException>(() => engine.SetNamedGroups(["secp256r1", "P-256"]));
                Assert.Throws<ArgumentException>(() => engine.SetNamedGroups([""]));
                Assert.Throws<NotSupportedException>(() => engine.SetNamedGroups(["unknown-group"]));
                Assert.Equal(new[] { "secp256r1" }, engine.GetNamedGroups());
                Assert.Equal(new[] { "X25519" }, context.Groups);
                var other = context.NewEngine(UnpooledByteBufAllocator.Default);
                try
                {
                    Assert.Equal(new[] { "X25519" }, other.GetNamedGroups());
                }
                finally
                {
                    other.Release();
                }
            }
            finally
            {
                engine.Release();
            }
        }
        finally
        {
            context.Release();
        }
    }

    [Fact]
    public void InvalidContextGroupsFailAtBuild()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var builder = SslContextBuilder.ForClient().SslProvider(SslProvider.OPENSSL)
                .Option(OpenSslContextOption.GROUPS, ["unknown-group"]);
        var failure = Assert.Throws<AuthenticationException>(() => builder.Build());
        Assert.Contains("[unknown-group]", failure.Message);
    }

    [Fact]
    public void BoringSslHasX25519MLKEM768EnabledAndPreferredByDefault()
    {
        if (OpenSsl.IsBoringSSL())
        {
            Assert.Equal("X25519MLKEM768", OpenSsl.NamedGroups[0]);
        }
        else
        {
            Assert.NotEqual("X25519MLKEM768", OpenSsl.NamedGroups[0]);
        }
    }

    [Fact]
    public void TestDefaultCiphers()
    {
        if (!OpenSsl.IsTlsv13Supported())
        {
            Assert.True(OpenSsl.DefaultCiphers.Count <= SslUtils.DEFAULT_CIPHER_SUITES.Length);
        }
    }

    [Fact]
    public void AvailableJavaCipherSuitesMustNotContainNullOrEmptyElement()
    {
        foreach (string suite in OpenSsl.AvailableJavaCipherSuites())
        {
            Assert.NotNull(suite);
            Assert.NotEmpty(suite);
        }
    }

    [Fact]
    public void AvailableOpenSslCipherSuitesMustNotContainNullOrEmptyElement()
    {
        foreach (string suite in OpenSsl.AvailableOpenSslCipherSuites())
        {
            Assert.NotNull(suite);
            Assert.NotEmpty(suite);
        }
    }
}
