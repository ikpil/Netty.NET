/*
 * Copyright 2018 The Netty Project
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
using System.Collections.Generic;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslKeyMaterialManagerTest
{
    [Fact]
    public void TestChooseClientAliasReturnsNull()
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var keyManager = new KeyManager();
        var manager = new OpenSslKeyMaterialManager(new RejectLookupProvider(keyManager), false);
        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection engine = SSL.NewSSL(ctx, false);
        manager.SetKeyMaterialClientSide(engine, Array.Empty<string>(), null);
        Assert.Same(engine, keyManager.Engine);
    }

    private sealed class RejectLookupProvider : OpenSslKeyMaterialProvider
    {
        internal RejectLookupProvider(IX509KeyManager manager) : base(manager, null)
        {
        }

        internal override IOpenSslKeyMaterial ChooseKeyMaterial(IByteBufAllocator allocator, string alias)
        {
            Assert.Fail("Should not be called when alias is null");
            return null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingServerAliasPreservesHandshakeFailure(bool delegated)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        var keyManager = new KeyManager();
        ReferenceCountedOpenSslContext.SetCertificateCallback(serverCtx, new RejectLookupProvider(keyManager), false);
        SSLContext.SetUseTasks(serverCtx, delegated);
        using SSL.Connection client = SSL.NewSSL(clientCtx, false);
        using SSL.Connection server = SSL.NewSSL(serverCtx, true);
        ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, 65536);
        ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, 65536);
        Memory<byte> empty = new byte[1].AsMemory(0, 0);
        Assert.False(DoHandshake(client, clientBio, ref empty));
        Memory<byte> request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
        SSL.BioSetByteBuffer(serverBio, request, request.Length, false);
        try
        {
            if (delegated)
            {
                Assert.Equal(SSL.SSL_ERROR_WANT_X509_LOOKUP, SSL.GetError(server, SSL.DoHandshake(server)));
                SSL.GetTask(server).Run();
            }

            var cause = Assert.Throws<AuthenticationException>(() => SSL.DoHandshake(server));
            Assert.StartsWith("Unable to find key material for auth method(s)", cause.Message);
            Assert.Contains("RSA", keyManager.ServerTypes);
        }
        finally
        {
            SSL.BioClearByteBuffer(serverBio);
            SSL.ClearError();
        }
    }

    private static void RequestIssuer(SSLContext server, SSLContext client, X509Certificate2 issuer)
    {
        IntPtr bio = ReferenceCountedOpenSslContext.ToBIO(UnpooledByteBufAllocator.Default, new object[] { issuer });
        try
        {
            Assert.False(SSLContext.SetCACertificateBio(server, IntPtr.Zero));
            Assert.False(SSLContext.SetCACertificateBio(client, bio));
            Assert.True(SSLContext.SetCACertificateBio(server, bio));
            Assert.False(SSLContext.SetCACertificateBio(server, bio));
        }
        finally
        {
            ReferenceCountedOpenSslContext.FreeBio(bio);
        }
    }

    private static void SetSignatureSchemes(SSL.Connection client)
    {
        const int SSL_CTRL_SET_SIGALGS_LIST = 98;
        IntPtr schemes = Marshal.StringToCoTaskMemUTF8(
            "ecdsa_secp256r1_sha256:ecdsa_secp384r1_sha384:rsa_pss_rsae_sha256:rsa_pkcs1_sha256");
        try
        {
            Assert.Equal(1, LibSsl.Functions.SSL_ctrl(client, SSL_CTRL_SET_SIGALGS_LIST, default, schemes).Value);
        }
        finally
        {
            Marshal.FreeCoTaskMem(schemes);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void SelectCertificatesDuringMutualHandshake(bool tls12, bool legacyClient)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        var serverBundle = new CertificateBuilder()
            .Rsa2048()
            .Subject("cn=server")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        var clientBundle = new CertificateBuilder()
            .Rsa2048()
            .Subject("cn=client")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        using var serverCert = serverBundle.GetCertificate();
        using var clientCert = clientBundle.GetCertificate();
        using var serverKey = (AsymmetricAlgorithm)serverBundle.GetKeyPair();
        using var clientKey = (AsymmetricAlgorithm)clientBundle.GetKeyPair();
        var serverManager = new KeyManager { Certificate = serverCert, Key = serverKey };
        var clientManager = new KeyManager { Certificate = clientCert, Key = clientKey };
        var serverProvider = new OpenSslKeyMaterialProvider(serverManager, null);
        var clientProvider = new OpenSslKeyMaterialProvider(clientManager, null);
        try
        {
            using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
            using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
            if (tls12)
            {
                SSLContext.SetOptions(serverCtx, SSL.SSL_OP_NO_TLSV1_3);
                SSLContext.SetOptions(clientCtx, SSL.SSL_OP_NO_TLSV1_3);
            }

            ReferenceCountedOpenSslContext.SetCertificateCallback(serverCtx, serverProvider, false);
            var request = new ClientRequest(clientProvider);
            if (legacyClient)
            {
#pragma warning disable CS0618
                SSLContext.SetCertRequestedCallback(clientCtx, request);
#pragma warning restore CS0618
            }
            else
            {
                ReferenceCountedOpenSslContext.SetCertificateCallback(clientCtx, clientProvider, false);
            }

            SSLContext.SetVerify(serverCtx, SSL.SSL_CVERIFY_REQUIRED, 10);
            SSLContext.SetVerify(clientCtx, SSL.SSL_CVERIFY_OPTIONAL, 10);
            var clientVerifier = new PeerVerifier(serverCert);
            var serverVerifier = new PeerVerifier(clientCert);
            if (legacyClient)
            {
                RequestIssuer(serverCtx, clientCtx, clientCert);
                SSLContext.SetCertVerifyCallback(clientCtx, clientVerifier);
                SSLContext.SetCertVerifyCallback(serverCtx, serverVerifier);
            }
            else
            {
                ReferenceCountedOpenSslContext.SetVerifyCallback(clientCtx, clientVerifier.TrustManager("server"));
                ReferenceCountedOpenSslContext.SetVerifyCallback(serverCtx, serverVerifier.TrustManager(null));
            }

            using SSL.Connection client = SSL.NewSSL(clientCtx, false);
            using SSL.Connection server = SSL.NewSSL(serverCtx, true);
            if (!tls12)
            {
                SetSignatureSchemes(client);
            }

            ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, 65536);
            ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, 65536);
            Memory<byte> clientToServer = new byte[1].AsMemory(0, 0);
            Memory<byte> serverToClient = new byte[1].AsMemory(0, 0);
            bool clientDone = false;
            bool serverDone = false;
            for (int i = 0; i < 10 && !(clientDone && serverDone); i++)
            {
                clientDone = DoHandshake(client, clientBio, ref serverToClient);
                clientToServer = Append(clientToServer, OpenSslByteBufferHandshakeTest.Flush(clientBio));
                serverDone = DoHandshake(server, serverBio, ref clientToServer);
                serverToClient = Append(serverToClient, OpenSslByteBufferHandshakeTest.Flush(serverBio));
            }

            Assert.True(clientDone);
            Assert.True(serverDone);
            Assert.True(clientVerifier.Verified);
            Assert.True(serverVerifier.Verified);
            Assert.Equal(tls12 ? 0x0303 : 0x0304, SSL.GetVersionInt(server));
            Assert.Same(server, serverManager.Engine);
            Assert.Same(serverCert, Assert.Single(server.LocalCertificates));
            Assert.Equal("RSA", serverManager.ServerTypes[^1]);
            if (!tls12)
            {
                Assert.Equal(new[] { "EC", "RSA" }, serverManager.ServerTypes);
            }

            if (legacyClient)
            {
                Assert.Same(client, request.Engine);
                Assert.Equal(clientCert.SubjectName.RawData, Assert.Single(request.Issuers));
                Assert.Null(clientManager.Engine);
                if (tls12)
                {
                    Assert.Contains(ICertificateRequestedCallback.TLS_CT_RSA_SIGN, request.Types);
                }
                else
                {
                    Assert.Null(request.Types);
                }
            }
            else
            {
                Assert.Same(client, clientVerifier.Engine);
                Assert.Same(server, serverVerifier.Engine);
                Assert.Same(client, clientManager.Engine);
                Assert.Same(clientCert, Assert.Single(client.LocalCertificates));
                Assert.Equal(clientCert.SubjectName.RawData, Assert.Single(clientManager.Issuers).RawData);
                Assert.Contains("RSA", clientManager.ClientTypes);
                if (!tls12)
                {
                    Assert.Equal(new[] { "RSA", "DH_RSA", "EC", "EC_RSA", "EC_EC" }, clientManager.ClientTypes);
                }
            }
        }
        finally
        {
            serverProvider.Destroy();
            clientProvider.Destroy();
        }
    }

    private sealed class ClientRequest : ICertificateRequestedCallback
    {
        private readonly OpenSslKeyMaterialProvider _provider;

        internal SSL.Connection Engine { get; private set; }
        internal byte[] Types { get; private set; }
        internal byte[][] Issuers { get; private set; }

        internal ClientRequest(OpenSslKeyMaterialProvider provider)
        {
            _provider = provider;
        }

        public void Requested(SSL.Connection ssl, ref IntPtr certOut, ref IntPtr keyOut, byte[] keyTypeBytes,
            byte[][] asn1DerEncodedPrincipals)
        {
            Engine = ssl;
            Types = keyTypeBytes;
            Issuers = asn1DerEncodedPrincipals;
            var material = _provider.ChooseKeyMaterial(UnpooledByteBufAllocator.Default, "client");
            try
            {
#pragma warning disable CS0618
                SSL.SetKeyMaterialClientSide(ssl, ref certOut, ref keyOut,
                    material.CertificateChainAddress(), material.PrivateKeyAddress());
#pragma warning restore CS0618
            }
            finally
            {
                material.Release();
            }
        }
    }

    private sealed class PeerVerifier : CertificateVerifier
    {
        private readonly X509Certificate2 _peer;

        internal bool Verified { get; private set; }
        internal SSL.Connection Engine { get; private set; }

        internal OpenSslX509TrustManager TrustManager(string targetHost)
        {
            var policy = SslContext.BuildTrustManagerFactory([_peer], null, null);
            return new OpenSslX509TrustManager(policy, (sender, certificate, chain, errors) =>
            {
                Engine = (SSL.Connection)sender;
                Verified = errors == SslPolicyErrors.None && _peer.RawData.AsSpan().SequenceEqual(certificate.GetRawCertData());
                return Verified;
            }, targetHost);
        }

        internal PeerVerifier(X509Certificate2 peer)
        {
            _peer = peer;
        }

        public override int Verify(IntPtr ssl, byte[][] x509, string authAlgorithm)
        {
            Verified = _peer.RawData.AsSpan().SequenceEqual(x509[0]);
            return Verified ? X509_V_OK : X509_V_ERR_CERT_REJECTED;
        }
    }

    private sealed class KeyManager : IX509ExtendedKeyManager
    {
        internal X509Certificate2 Certificate { get; init; }
        internal AsymmetricAlgorithm Key { get; init; }
        internal SSL.Connection Engine { get; private set; }
        internal X500DistinguishedName[] Issuers { get; private set; }
        internal string[] ClientTypes { get; private set; }
        internal List<string> ServerTypes { get; } = new();

        public string ChooseEngineClientAlias(string[] keyTypes, X500DistinguishedName[] issuers, SSL.Connection engine)
        {
            Engine = engine;
            Issuers = issuers;
            ClientTypes = keyTypes;
            return Array.IndexOf(keyTypes, "RSA") >= 0 ? "client" : null;
        }

        public string ChooseEngineServerAlias(string keyType, X500DistinguishedName[] issuers, SSL.Connection engine)
        {
            Engine = engine;
            ServerTypes.Add(keyType);
            return Certificate != null && keyType == "RSA" ? "server" : null;
        }

        public string ChooseClientAlias(string[] keyTypes, X500DistinguishedName[] issuers)
        {
            throw new InvalidOperationException();
        }

        public string ChooseServerAlias(string keyType, X500DistinguishedName[] issuers)
        {
            throw new InvalidOperationException();
        }

        public X509Certificate2[] GetCertificateChain(string alias)
        {
            return [Certificate];
        }

        public object GetPrivateKey(string alias)
        {
            return Key;
        }
    }
}
