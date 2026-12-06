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
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using static Netty.NET.PkiTesting.CertificateBuilder;

namespace Netty.NET.PkiTesting.Tests;

public class SelfSignedCertificateTest
{
    [Theory]
    [MemberData(nameof(CertificateBuilderTest.AlgorithmsNamed), "ecp256,rsa2048", MemberType = typeof(CertificateBuilderTest))]
    public void FqdnAsteriskDoesNotThrowTest(Algorithm algorithm)
    {
        WriteCertificateFiles(SelfSignedCertificateBuilder(algorithm, "*.netty.io"));
    }

    [Fact]
    public void FqdnAsteriskFileNameTest()
    {
        (string certificateName, string privateKeyName) =
            WriteCertificateFiles(SelfSignedCertificateBuilder(Algorithm.ecp256, "*.netty.io"));

        Assert.DoesNotContain("*", certificateName);
        Assert.DoesNotContain("*", privateKeyName);
    }

    [Fact]
    public void TestGenerateRsaCertificate()
    {
        X509Bundle bundle = SelfSignedCertificateBuilder(Algorithm.rsa2048, "example.com").BuildSelfSigned();
        using X509Certificate2 generatedCertificate = bundle.GetCertificate();
        using AsymmetricAlgorithm keyPair = (AsymmetricAlgorithm)bundle.GetKeyPair();
        FileInfo certificateFile = bundle.ToTempRootCertPem();
        FileInfo privateKeyFile = null;

        try
        {
            privateKeyFile = bundle.ToTempPrivateKeyPem();
            Assert.IsAssignableFrom<RSA>(Algorithms.GetPrivate(keyPair));

            using X509Certificate2 certificate = X509Certificate2.CreateFromPem(File.ReadAllText(certificateFile.FullName));
            Assert.InRange(DateTime.UtcNow, certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime());
            Assert.Equal("CN=example.com", certificate.Subject);
        }
        finally
        {
            privateKeyFile?.Delete();
            certificateFile.Delete();
        }
    }

    [Fact]
    public void TestGenerate()
    {
        CertificateBuilder builder = SelfSignedCertificateBuilder(Algorithm.rsa2048, "netty.io")
            .NotBefore(DateTimeOffset.UtcNow)
            .NotAfter(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero));
        (string certificateName, string privateKeyName) = WriteCertificateFiles(builder);

        Assert.NotEmpty(certificateName);
        Assert.NotEmpty(privateKeyName);
    }

    private static (string CertificateName, string PrivateKeyName) WriteCertificateFiles(CertificateBuilder builder)
    {
        X509Bundle bundle = builder.BuildSelfSigned();
        using X509Certificate2 certificate = bundle.GetCertificate();
        using AsymmetricAlgorithm keyPair = (AsymmetricAlgorithm)bundle.GetKeyPair();
        FileInfo certificateFile = bundle.ToTempRootCertPem();
        FileInfo privateKeyFile = null;

        try
        {
            privateKeyFile = bundle.ToTempPrivateKeyPem();
            return (certificateFile.Name, privateKeyFile.Name);
        }
        finally
        {
            privateKeyFile?.Delete();
            certificateFile.Delete();
        }
    }

    private static CertificateBuilder SelfSignedCertificateBuilder(Algorithm algorithm, string fqdn)
    {
        // BuildSelfSigned returns a root CA bundle in PkiTesting.
        return new CertificateBuilder()
            .WithAlgorithm(algorithm)
            .Subject("CN=" + fqdn)
            .SetIsCertificateAuthority(true);
    }
}
