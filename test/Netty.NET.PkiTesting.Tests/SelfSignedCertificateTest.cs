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
        WriteWildcardCertificateFiles(algorithm);
    }

    [Fact]
    public void FqdnAsteriskFileNameTest()
    {
        (string certificateName, string privateKeyName) = WriteWildcardCertificateFiles(Algorithm.ecp256);

        Assert.DoesNotContain("*", certificateName);
        Assert.DoesNotContain("*", privateKeyName);
    }

    [Fact]
    public void TestGenerateRsaCertificate()
    {
        X509Bundle bundle = BuildSelfSignedCertificate(Algorithm.rsa2048, "example.com");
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

    private static (string CertificateName, string PrivateKeyName) WriteWildcardCertificateFiles(Algorithm algorithm)
    {
        X509Bundle bundle = BuildSelfSignedCertificate(algorithm, "*.netty.io");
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

    private static X509Bundle BuildSelfSignedCertificate(Algorithm algorithm, string fqdn)
    {
        // BuildSelfSigned returns a root CA bundle in PkiTesting.
        return new CertificateBuilder()
            .WithAlgorithm(algorithm)
            .Subject("CN=" + fqdn)
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
    }
}
