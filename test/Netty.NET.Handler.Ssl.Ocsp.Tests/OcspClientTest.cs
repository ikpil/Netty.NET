/*
 * Copyright 2022 The Netty Project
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
using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Http;
using Netty.NET.PkiTesting;
using Netty.NET.Resolver.Dns;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using HttpVersion = Netty.NET.Handler.Codec.Http.HttpVersion;

namespace Netty.NET.Handler.Ssl.Ocsp.Tests;

public class OcspClientTest : AbstractOcspTest
{
    [Fact(Timeout = 60000)]
    public async Task SimpleOcspQueryTest()
    {
        X509Bundle issuer = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=TrustedRootCA")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        CancellationToken token = TestContext.Current.CancellationToken;
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IChannel server = null;
        try
        {
            server = await StartOcspResponder(group, issuer, token);

            int port = ((IPEndPoint) server.LocalAddress()).Port;
            byte[] aia = AuthorityInformationAccess.OcspUri("http://" + IPAddress.Loopback + ':' + port + '/');
            X509Bundle certificate = new CertificateBuilder()
                    .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                    .Subject("CN=TargetServer")
                    .AddExtensionOctetString("1.3.6.1.5.5.7.1.1", false, aia)
                    .BuildIssuedBy(issuer);

            IoTransport transport = CreateDefaultTransport();
            using DnsNameResolver resolver = OcspServerCertificateValidator.InvokeCreateDefaultResolver(transport);
            TaskCompletionSource<BasicOcspResp> promise = new(TaskCreationOptions.RunContinuationsAsynchronously);
            OcspClient.Query(certificate.GetCertificate(), issuer.GetCertificate(), true, transport, resolver, promise);
            BasicOcspResp response = await promise.Task.WaitAsync(TimeSpan.FromSeconds(10), token);

            // A null status means the certificate is valid.
            Assert.Null(Assert.Single(response.GetResponses()).GetCertStatus());
        }
        finally
        {
            if (server != null)
            {
                await server.CloseAsync();
            }

            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
    }

    [Fact(Timeout = 60000)]
    public async Task TestSimpleQueryTest()
    {
        // Everything stays on the loopback interface so the test does not depend on external hosts.
        X509Bundle issuer = new CertificateBuilder()
            .Rsa2048()
            .Subject("CN=OcspIssuerCA")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        CancellationToken token = TestContext.Current.CancellationToken;
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(2, NioIoHandler.NewFactory());
        IChannel ocspResponder = null;
        IChannel tlsServer = null;
        IChannel tlsConnection = null;
        SslContext serverContext = null;

        try
        {
            ocspResponder = await StartOcspResponder(group, issuer, token);
            int ocspPort = ((IPEndPoint)ocspResponder.LocalAddress()).Port;

            // Point the server certificate at the local OCSP responder using the AIA extension.
            byte[] aia = AuthorityInformationAccess.OcspUri("http://" + IPAddress.Loopback + ':' + ocspPort + '/');
            X509Bundle serverBundle = new CertificateBuilder()
                .Rsa2048()
                .Subject("CN=localhost")
                .AddSanDnsName("localhost")
                .AddExtendedKeyUsageServerAuth()
                .AddExtensionOctetString("1.3.6.1.5.5.7.1.1", false, aia)
                .BuildIssuedBy(issuer);

            // Only SChannel may persist the test CA. OpenSSL needs the issuer on the wire.
            var chain = OperatingSystem.IsWindows() && SslContext.DefaultServerProvider() == SslProvider.JDK
                ? serverBundle.GetCertificatePath()
                : serverBundle.GetCertificatePathWithRoot();
            serverContext = SslContextBuilder.ForServer((AsymmetricAlgorithm)serverBundle.GetKeyPair(), chain)
                .Build();
            tlsServer = await new ServerBootstrap()
                .Group(group)
                .Channel<NioServerSocketChannel>()
                .ChildHandler(new ActionChannelInitializer<ISocketChannel>(channel =>
                {
                    tlsConnection = channel;
                    channel.Pipeline().AddLast(serverContext.NewHandler(channel.Alloc()));
                }))
                .BindAsync(IPAddress.Loopback, 0, token);

            await CheckOcspValidation(group, (IPEndPoint)tlsServer.LocalAddress(), issuer, token);
        }
        finally
        {
            try
            {
                await Task.WhenAll(
                    tlsConnection?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    tlsServer?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    ocspResponder?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask);
            }
            finally
            {
                ReferenceCountUtil.Release(serverContext);
                await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(1));
            }
        }
    }

    private async Task CheckOcspValidation(IEventLoopGroup group, IPEndPoint serverAddress, X509Bundle issuer,
        CancellationToken token)
    {
        IoTransport transport = CreateDefaultTransport();
        using DnsNameResolver resolver = OcspServerCertificateValidator.InvokeCreateDefaultResolver(transport);
        TaskCompletionSource<OcspResponse.Status> status = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SslContext sslContext = SslContextBuilder.ForClient().TrustManager(issuer.GetCertificate()).Build();

        IChannel channel = null;
        try
        {
            channel = await new Bootstrap()
                .Group(group)
                .Channel<NioSocketChannel>()
                .Option(ChannelOption.TCP_NODELAY, true)
                .Handler(new ActionChannelInitializer<ISocketChannel>(socket =>
                {
                    socket.Pipeline().AddLast(sslContext.NewHandler(socket.Alloc(), "localhost", serverAddress.Port),
                        new OcspServerCertificateValidator(false, transport, resolver),
                        new ValidationHandler(status));
                }))
                .ConnectAsync(serverAddress, token);

            Assert.Equal(OcspResponse.Status.VALID, await status.Task.WaitAsync(TimeSpan.FromMinutes(1), token));
            await channel.CloseFuture().WaitAsync(token);
        }
        finally
        {
            ReferenceCountUtil.Release(sslContext);
            if (channel != null)
            {
                await channel.CloseAsync(CancellationToken.None);
            }
        }
    }

    private static Task<IChannel> StartOcspResponder(IEventLoopGroup group, X509Bundle issuer, CancellationToken token)
    {
        return new ServerBootstrap()
            .Group(group)
            .Channel<NioServerSocketChannel>()
            .ChildHandler(new ActionChannelInitializer<ISocketChannel>(channel =>
            {
                channel.Pipeline().AddLast(new HttpServerCodec(), new HttpObjectAggregator(64 * 1024),
                    new LocalOcspResponder(issuer));
            }))
            .BindAsync(IPAddress.Loopback, 0, token);
    }

    private sealed class ValidationHandler(TaskCompletionSource<OcspResponse.Status> status)
        : SimpleChannelInboundHandler<object>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, object msg)
        {
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is OcspValidationEvent validation)
            {
                OcspResponse.Status result = validation.Response().GetStatus();
                _ = ctx.CloseAsync();
                status.TrySetResult(result);
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _ = ctx.CloseAsync();
            status.TrySetException(cause);
        }
    }

    /** Responds to the client's OCSP request with a signed good status and echoes any request nonce. */
    private sealed class LocalOcspResponder(X509Bundle issuer) : SimpleChannelInboundHandler<IFullHttpRequest>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, IFullHttpRequest request)
        {
            Assert.Equal(HttpMethod.POST, request.Method());
            Assert.Equal("application/ocsp-request", request.Headers().GetAsString(HttpHeaderNames.CONTENT_TYPE));

            byte[] bytes = new byte[request.Content().ReadableBytes()];
            request.Content().ReadBytes(bytes);
            AsnReader tbsRequest = new AsnReader(bytes, AsnEncodingRules.DER).ReadSequence().ReadSequence();
            AsnReader requests = tbsRequest.ReadSequence();
            X509Certificate2 certificate = issuer.GetCertificate();
            BasicOcspRespBuilder builder = new(new RespId(certificate.SubjectName));

            while (requests.HasData)
            {
                builder.AddResponse(CertificateId.Read(requests.ReadSequence()), CertificateStatus.GOOD);
            }

            if (tbsRequest.HasData)
            {
                AsnReader extensions = tbsRequest.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 2, true));
                builder.SetResponseExtensions(OcspExtension.ReadAll(extensions).FindAll(
                    extension => extension.ExtnId == OcspObjectIdentifiers.IdPkixOcspNonce));
            }

            ContentSigner signer = new("SHA256withRSA", (AsymmetricAlgorithm) issuer.GetKeyPair());
            BasicOcspResp response = builder.Build(signer, new[] { certificate }, DateTimeOffset.UtcNow);
            byte[] encoded = OcspRespBuilder.Build(OcspResponseStatus.Successful, response);
            IFullHttpResponse message = new DefaultFullHttpResponse(HttpVersion.HTTP_1_1,
                    HttpResponseStatus.OK, Unpooled.WrappedBuffer(encoded));
            message.Headers().Set(HttpHeaderNames.CONTENT_TYPE, "application/ocsp-response");
            message.Headers().SetInt(HttpHeaderNames.CONTENT_LENGTH, encoded.Length);
            _ = SendResponseAsync(ctx, message);
        }

        private static async Task SendResponseAsync(IChannelHandlerContext ctx, IFullHttpResponse response)
        {
            try
            {
                await ctx.WriteAndFlushAsync(response);
            }
            finally
            {
                await ctx.CloseAsync();
            }
        }
    }

    [Fact]
    public void ValidateSignatureWithIncludedChainSucceeds()
    {
        X509Bundle rootIssuer = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeRootCA")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        X509Bundle intermediateIssuer = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeIntermediateCA")
                .SetIsCertificateAuthority(true)
                .BuildIssuedBy(rootIssuer);

        X509Bundle ocspResponder = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeOCSPResponder")
                .AddExtendedKeyUsageOcspSigning()
                .BuildIssuedBy(intermediateIssuer);

        // Create actual OCSP response with the responder's certificate
        X509Certificate2 responderHolder = ocspResponder.GetCertificate();
        X509Certificate2 intermediateHolder = intermediateIssuer.GetCertificate();

        // Create a minimal BasicOCSPResp that contains the certificate chain
        BasicOcspResp resp = CreateBasicOcspResponse(
                ocspResponder,
                new X509Certificate2[] { responderHolder, intermediateHolder }
        );

        OcspClient.ValidateSignature(resp, intermediateIssuer.GetCertificate());
    }

    [Fact]
    public void ValidateSignatureWithInvalidChainThrows()
    {
        // Build an unrelated responder chain so nothing is signed by the provided issuer (using RSA)
        X509Bundle issuerBundle = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=Issuer")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        // Different CA
        X509Bundle otherRoot = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeRootCA")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        X509Bundle otherIntermediate = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeIntermediateCA")
                .SetIsCertificateAuthority(true)
                .BuildIssuedBy(otherRoot);

        X509Bundle otherResponder = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=SomeResponder")
                .BuildIssuedBy(otherIntermediate);

        X509Certificate2 responderHolder = otherResponder.GetCertificate();
        X509Certificate2 intermediateHolder = otherIntermediate.GetCertificate();

        // Create actual OCSP response with untrusted chain
        BasicOcspResp resp = CreateBasicOcspResponse(
                otherResponder,
                new X509Certificate2[] { responderHolder, intermediateHolder }
        );

        Assert.Throws<CryptographicException>(() =>
                OcspClient.ValidateSignature(resp, issuerBundle.GetCertificate())
        );
    }

    [Fact]
    public void ValidateDelegateResponderWithoutEkuMustThrow()
    {
        X509Bundle caRoot = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=TrustedRootCA")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();

        X509Bundle badActorCert = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=BadActorServer")
            .BuildIssuedBy(caRoot);

        X509Certificate2 badActorHolder = badActorCert.GetCertificate();

        BasicOcspResp forgedResponse = CreateBasicOcspResponse(
            badActorCert,
            new X509Certificate2[] { badActorHolder }
        );

        CryptographicException e = Assert.Throws<CryptographicException>(
            () => OcspClient.ValidateSignature(forgedResponse, caRoot.GetCertificate()));
        Assert.Contains("OCSP Responder is not authorized to sign OCSP responses", e.Message);
    }

    [Fact]
    public void ValidateDirectResponderWithoutEkuMustNotThrow()
    {
        X509Bundle caRoot = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=TrustedRootCA")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();

        BasicOcspResp response = CreateBasicOcspResponse(
            caRoot,
            new X509Certificate2[] { caRoot.GetCertificate() }
        );

        OcspClient.ValidateSignature(response, caRoot.GetCertificate());
    }

    [Fact]
    public void ValidateSignatureWithReissuedIssuerCertificateSucceeds()
    {
        X509Bundle caRoot = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=TrustedRootCA")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();

        X509Bundle reissuedCaRoot = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=TrustedRootCA")
            .SetIsCertificateAuthority(true)
            .KeyPair(caRoot.GetKeyPair())
            .BuildIssuedBy(caRoot);

        Assert.NotEqual(caRoot.GetCertificate().RawData, reissuedCaRoot.GetCertificate().RawData);

        X509Certificate2 reissuedHolder = reissuedCaRoot.GetCertificate();
        BasicOcspResp resp = CreateBasicOcspResponse(reissuedCaRoot, new X509Certificate2[] { reissuedHolder });

        OcspClient.ValidateSignature(resp, caRoot.GetCertificate());
    }

    [Fact]
    public void ValidateSignatureWithIndirectlyIssuedResponderThrows()
    {
        X509Bundle caRoot = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=TrustedRootCA")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();

        // Chains up to caRoot, but did not issue the certificate in question.
        X509Bundle intermediateCa = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=SomeIntermediateCA")
            .SetIsCertificateAuthority(true)
            .BuildIssuedBy(caRoot);

        X509Bundle indirectResponder = new CertificateBuilder()
            .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
            .Subject("CN=IndirectOCSPResponder")
            .AddExtendedKeyUsageOcspSigning()
            .BuildIssuedBy(intermediateCa);

        X509Certificate2 responderHolder = indirectResponder.GetCertificate();
        X509Certificate2 intermediateHolder = intermediateCa.GetCertificate();

        BasicOcspResp forgedResponse = CreateBasicOcspResponse(indirectResponder,
            new X509Certificate2[] { responderHolder, intermediateHolder });

        Assert.Throws<CryptographicException>(
            () => OcspClient.ValidateSignature(forgedResponse, caRoot.GetCertificate()));
    }

    [Theory]
    [InlineData("unrelated-certificate")]
    [InlineData("non-basic-response-type")]
    [InlineData("null-response-bytes")]
    public async Task TestCertIdBypass(string scenario)
    {
        X509Bundle caRoot = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=TrustedRootCA")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        byte[] aia = AuthorityInformationAccess.OcspUri("http://localhost/");
        X509Bundle targetCert = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=TargetServer")
                .AddExtensionOctetString("1.3.6.1.5.5.7.1.1", false, aia)
                .BuildIssuedBy(caRoot);

        byte[] forgedResponseEncoded = ForgedResponse(scenario, caRoot);
        IEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            IoTransport transport = IoTransport.Create(group.Next(), () =>
            {
                NioSocketChannel channel = new NioSocketChannel();
                channel.Pipeline().AddFirst(new ForgedResponseHandler(forgedResponseEncoded));
                return channel;
            }, () => new NioDatagramChannel());

            DnsNameResolver resolver = OcspServerCertificateValidator.InvokeCreateDefaultResolver(transport);
            TaskCompletionSource<BasicOcspResp> promise = new TaskCompletionSource<BasicOcspResp>();
            OcspClient.Query(
                    targetCert.GetCertificate(), caRoot.GetCertificate(), false,
                    transport, resolver, promise);

            await ((Task) promise.Task).ContinueWith(static _ =>
            {
            }, TestContext.Current.CancellationToken,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            Assert.False(promise.Task.IsCompletedSuccessfully);
            resolver.Dispose();
        }
        finally
        {
            _ = group.ShutdownGracefullyAsync();
        }
    }

    private sealed class ForgedResponseHandler : ChannelOutboundHandlerAdapter
    {
        private readonly byte[] forgedResponseEncoded;

        internal ForgedResponseHandler(byte[] forgedResponseEncoded)
        {
            this.forgedResponseEncoded = forgedResponseEncoded;
        }

        public override Task ConnectAsync(IChannelHandlerContext ctx, EndPoint remoteAddress,
                                          EndPoint localAddress, CancellationToken cancellationToken)
        {
            ctx.Executor().Execute(() =>
            {
                ctx.Pipeline().FireChannelActive();
                DefaultFullHttpResponse httpResponse = new DefaultFullHttpResponse(HttpVersion.HTTP_1_1,
                        HttpResponseStatus.OK, Unpooled.WrappedBuffer(forgedResponseEncoded));
                httpResponse.Headers().Set(HttpHeaderNames.CONTENT_TYPE, "application/ocsp-response");
                httpResponse.Headers().Set(HttpHeaderNames.CONTENT_LENGTH,
                        httpResponse.Content().ReadableBytes());

                ctx.Pipeline().FireChannelRead(httpResponse);
            });
            return Task.CompletedTask;
        }
    }

    private static byte[] ForgedResponse(string scenario, X509Bundle caRoot)
    {
        if ("non-basic-response-type".Equals(scenario))
        {
            return OcspRespBuilder.Encode(OcspResponseStatus.Successful, "1.2.3.4.5", new byte[] { 0x30, 0x00 });
        }
        if ("null-response-bytes".Equals(scenario))
        {
            return OcspRespBuilder.Encode(OcspResponseStatus.Unauthorized, null, null);
        }

        X509Certificate2 caHolder = caRoot.GetCertificate();
        BasicOcspResp forgedBasicResp = CreateBasicOcspResponse(caRoot, new X509Certificate2[] { caHolder });
        return OcspRespBuilder.Build(OcspResponseStatus.Successful, forgedBasicResp);
    }

    private static BasicOcspResp CreateBasicOcspResponse(X509Bundle responderBundle,
                                                         X509Certificate2[] certChain)
    {
        X509Bundle dummyCert = new CertificateBuilder()
                .WithAlgorithm(CertificateBuilder.Algorithm.rsa2048)
                .Subject("CN=DummyCert")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        // Create certificate ID for OCSP response
        CertificateId certId = CertificateId.Create(
                OcspObjectIdentifiers.IdSha1,
                dummyCert.GetCertificate(),
                CertificateId.SerialNumberOf(dummyCert.GetCertificate())
        );

        // Create response builder with responder ID based on certificate
        X509Certificate2 responderHolder = responderBundle.GetCertificate();
        RespId respID = new RespId(responderHolder.SubjectName);

        BasicOcspRespBuilder respBuilder = new BasicOcspRespBuilder(respID);

        // Add response for the certificate (status: good)
        respBuilder.AddResponse(certId, CertificateStatus.GOOD);

        // Build and sign the response with the responder's private key
        ContentSigner signer = new ContentSigner("SHA256withRSA",
                (AsymmetricAlgorithm) responderBundle.GetKeyPair());

        return respBuilder.Build(signer, certChain, DateTimeOffset.UtcNow);
    }
}
