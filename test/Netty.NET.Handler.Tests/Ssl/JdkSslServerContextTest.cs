/*
 * Copyright 2016 The Netty Project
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

using System.IO;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

// CLR: the inherited SslContextTest tests run for this class as in Java. JdkSslServerContext is @Deprecated with
// "@deprecated Use {@link SslContextBuilder} to create {@link JdkSslContext} instances and only use {@link JdkSslContext} in
// your code." and is not ported (deprecated-not-ported), so newSslContext builds the server context of
// JdkSslServerContext(certChainFile, keyFile, keyPassword) with SslContextBuilder.forServer(File, File, String) and the JDK
// provider (see SslContextTest.TestSslContextWithUnencryptedPrivateKeyEmptyPass for the exception it reports).
//
// Not ported (recorded as CLR-inapplicable in docs/handler-porting-manifest.json):
// - testWrappingOfTrustManager calls the package-private JdkSslServerContext.checkIfWrappingTrustManagerIsSupported(),
//   which asks whether the JDK lets the deprecated server context wrap its X509ExtendedTrustManager in an
//   EnhancingX509ExtendedTrustManager; JdkSslServerContext is not ported and EnhancingX509ExtendedTrustManager is
//   jvm-only-replaced (SslStream reports a host name mismatch as SslPolicyErrors.RemoteCertificateNameMismatch, see
//   src/Netty.NET.Handler/Ssl/JdkSslContext.cs).
// A null X509ChainPolicy uses system trust, matching JSSE's null trust manager array (Netty #14488).
public class JdkSslServerContextTest : SslContextTest
{
    [Fact]
    public void TestContextBuildsWithDefaultTrustManager()
    {
        FileInfo certificate = ResourcesUtil.GetFile(GetType(), "test.crt");
        FileInfo key = ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem");

        SslContext context = SslContextBuilder.ForServer(certificate, key)
                .SslProvider(SslProvider.JDK)
                .TrustManager((X509ChainPolicy) null)
                .Build();

        Assert.NotNull(context);
    }

    protected override SslContext NewSslContext(FileInfo crtFile, FileInfo keyFile, string pass)
    {
        return SslContextBuilder.ForServer(crtFile, keyFile, pass)
                .SslProvider(SslProvider.JDK)
                .Build();
    }
}
