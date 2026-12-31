/*
 * Copyright 2019 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version
 * 2.0 (the "License"); you may not use this file except in compliance with the
 * License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations under
 * the License.
 */

using System;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Ssl.IOpenSslPrivateKeyMethod;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslPrivateKeyMethodTest
{
    private sealed class Signer(RSA key, X509Certificate2 certificate) : IOpenSslPrivateKeyMethod
    {
        internal bool Called;
        internal bool ReturnNull;
        internal Exception Failure;

        public byte[] Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input)
        {
            Called = true;
            if (Failure != null)
            {
                throw Failure;
            }

            if (ReturnNull)
            {
                return null;
            }

            using var local = Assert.Single(engine.GetSession().GetLocalCertificates());
            Assert.Equal(certificate.GetPublicKey(), local.GetPublicKey());
            var padding = signatureAlgorithm switch
            {
                SSL_SIGN_RSA_PKCS1_SHA256 => RSASignaturePadding.Pkcs1,
                SSL_SIGN_RSA_PSS_RSAE_SHA256 => RSASignaturePadding.Pss,
                _ => throw new InvalidOperationException("Unexpected signature algorithm " + signatureAlgorithm)
            };
            return key.SignData(input, HashAlgorithmName.SHA256, padding);
        }

        public byte[] Decrypt(IOpenSslEngine engine, byte[] input)
        {
            throw new NotSupportedException();
        }
    }

    private static void WithEngine(Action<ReferenceCountedOpenSslServerContext, ReferenceCountedOpenSslEngine,
        Signer, RSA> test)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
                .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var certificate = bundle.GetCertificate();
        using var key = (RSA)bundle.GetKeyPair();
        using var factory = OpenSslX509KeyManagerFactory.NewKeyless(certificate);
        var context = (ReferenceCountedOpenSslServerContext)SslContextBuilder.ForServer(factory)
                .SslProvider(SslProvider.OPENSSL_REFCNT).Build();
        try
        {
            var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                var provider = context.SessionContext().KeyMaterialProvider;
                var material = provider.ChooseKeyMaterial(UnpooledByteBufAllocator.Default, SingleKeyManager.Alias);
                try
                {
                    engine.SetKeyMaterial(material);
                }
                finally
                {
                    material.Release();
                }

                test(context, engine, new Signer(key, certificate), key);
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

    [Theory]
    [InlineData(SSL_SIGN_RSA_PKCS1_SHA256)]
    [InlineData(SSL_SIGN_RSA_PSS_RSAE_SHA256)]
    public void SignWithMappedEngine(int scheme)
    {
        WithEngine((context, engine, signer, key) =>
        {
            var method = new ReferenceCountedOpenSslContext.PrivateKeyMethod(context.Ctx.State.Engines, signer);
            byte[] input = RandomNumberGenerator.GetBytes(64);
            byte[] signature = method.Sign(engine.SslPointer(), scheme, input);
            Assert.True(signer.Called);
            Assert.True(key.VerifyData(input, signature, HashAlgorithmName.SHA256,
                scheme == SSL_SIGN_RSA_PKCS1_SHA256 ? RSASignaturePadding.Pkcs1 : RSASignaturePadding.Pss));
            Assert.Throws<AuthenticationException>(() => method.Sign(IntPtr.Zero, scheme, input));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreserveSigningFailure(bool returnNull)
    {
        WithEngine((context, engine, signer, _) =>
        {
            var method = new ReferenceCountedOpenSslContext.PrivateKeyMethod(context.Ctx.State.Engines, signer);
            signer.ReturnNull = returnNull;
            signer.Failure = returnNull ? null : new CryptographicException();
            var cause = Assert.Throws<CryptographicException>(() =>
                method.Sign(engine.SslPointer(), SSL_SIGN_RSA_PKCS1_SHA256, [1]));
            Assert.Same(cause, context.Ctx.State.Engines.Get(engine.SslPointer()).PendingException);
            if (!returnNull)
            {
                Assert.Same(signer.Failure, cause);
            }
        });
    }
}
