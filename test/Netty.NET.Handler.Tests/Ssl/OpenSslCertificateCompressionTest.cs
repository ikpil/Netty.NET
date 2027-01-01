/*
 * Copyright 2022 The Netty Project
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
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;
using static Netty.NET.Handler.Ssl.OpenSslCertificateCompressionConfig.AlgorithmMode;
using static Netty.NET.Handler.Ssl.Tcnative.ICertificateCompressionAlgo;

namespace Netty.NET.Handler.Tests.Ssl;

// The disableExtensions properties are process-wide.
[CollectionDefinition(nameof(CertificateCompressionCollection), DisableParallelization = true)]
public sealed class CertificateCompressionCollection;

[Collection(nameof(CertificateCompressionCollection))]
public class OpenSslCertificateCompressionTest : IDisposable
{
    private X509Certificate2 _certificate;
    private AsymmetricAlgorithm _key;

    public void Dispose()
    {
        _certificate?.Dispose();
        _key?.Dispose();
    }

    private const string ClientProperty = "jdk.tls.client.disableExtensions";
    private const string ServerProperty = "jdk.tls.server.disableExtensions";
    private readonly TestCertCompressionAlgo _zlibServer = new(TLS_EXT_CERT_COMPRESSION_ZLIB);
    private readonly TestCertCompressionAlgo _brotliServer = new(TLS_EXT_CERT_COMPRESSION_BROTLI);
    private readonly TestCertCompressionAlgo _zstdServer = new(TLS_EXT_CERT_COMPRESSION_ZSTD);
    private readonly TestCertCompressionAlgo _zlibClient = new(TLS_EXT_CERT_COMPRESSION_ZLIB);
    private readonly TestCertCompressionAlgo _brotliClient = new(TLS_EXT_CERT_COMPRESSION_BROTLI);

    private static void RequireBoringSsl()
    {
        Assert.SkipUnless(OpenSsl.IsTlsv13Supported() && OpenSsl.IsBoringSSL(), "Requires BoringSSL TLS 1.3.");
    }

    [Fact]
    public async Task TestSimple()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient), Config(Compress, _brotliServer));
        AssertCompress(_brotliServer);
        AssertDecompress(_brotliClient);
    }

    [Fact]
    public async Task TestDefaultZlibCompression()
    {
        RequireBoringSsl();
        var client = new TrackingZlibAlgorithm();
        await RunCertCompressionTest(Config(Decompress, client), null);
        Assert.True(client.DecompressCalled);
    }

    [Fact]
    public async Task TestDefaultZlibDecompression()
    {
        RequireBoringSsl();
        var server = new TrackingZlibAlgorithm();
        await RunCertCompressionTest(null, Config(Compress, server));
        Assert.True(server.CompressCalled);
    }

    [Fact]
    public async Task TestEmptyConfigDisablesDefault()
    {
        RequireBoringSsl();
        var server = new TrackingZlibAlgorithm();
        await RunCertCompressionTest(OpenSslCertificateCompressionConfig.NewBuilder().Build(), Config(Compress, server));
        Assert.False(server.CompressCalled);
    }

    [Fact]
    public async Task TestClientDisableExtensionsDisablesDefaultConfig()
    {
        RequireBoringSsl();
        string previous = Environment.GetEnvironmentVariable(ClientProperty);
        try
        {
            Environment.SetEnvironmentVariable(ClientProperty, "compress_certificate_extra, compress_certificate");
            var server = new TrackingZlibAlgorithm();
            await RunCertCompressionTest(null, Config(Compress, server));
            Assert.False(server.CompressCalled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ClientProperty, previous);
        }
    }

    [Fact]
    public async Task TestServerDisableExtensionsDisablesDefaultConfig()
    {
        RequireBoringSsl();
        string previous = Environment.GetEnvironmentVariable(ServerProperty);
        try
        {
            Environment.SetEnvironmentVariable(ServerProperty, "compress_certificate, compress_certificate_extra");
            var client = new TrackingZlibAlgorithm();
            await RunCertCompressionTest(Config(Decompress, client), null);
            Assert.False(client.DecompressCalled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerProperty, previous);
        }
    }

    [Fact]
    public async Task TestExplicitConfigOverridesDisableExtensions()
    {
        RequireBoringSsl();
        string previousClient = Environment.GetEnvironmentVariable(ClientProperty);
        string previousServer = Environment.GetEnvironmentVariable(ServerProperty);
        try
        {
            Environment.SetEnvironmentVariable(ClientProperty, "compress_certificate_extra, compress_certificate");
            Environment.SetEnvironmentVariable(ServerProperty, "compress_certificate, compress_certificate_extra");
            var client = new TrackingZlibAlgorithm();
            var server = new TrackingZlibAlgorithm();
            await RunCertCompressionTest(Config(Decompress, client), Config(Compress, server));
            Assert.True(client.DecompressCalled);
            Assert.True(server.CompressCalled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ClientProperty, previousClient);
            Environment.SetEnvironmentVariable(ServerProperty, previousServer);
        }
    }

    [Fact]
    public async Task TestOtherDisabledExtensionsDoNotDisableDefaultConfig()
    {
        RequireBoringSsl();
        string previousClient = Environment.GetEnvironmentVariable(ClientProperty);
        string previousServer = Environment.GetEnvironmentVariable(ServerProperty);
        try
        {
            Environment.SetEnvironmentVariable(ClientProperty, "compress_certificate_extra");
            Environment.SetEnvironmentVariable(ServerProperty, "compress_certificate_extra");
            var server = new TrackingZlibAlgorithm();
            await RunCertCompressionTest(null, Config(Compress, server));
            Assert.True(server.CompressCalled);

            var client = new TrackingZlibAlgorithm();
            await RunCertCompressionTest(Config(Decompress, client), null);
            Assert.True(client.DecompressCalled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ClientProperty, previousClient);
            Environment.SetEnvironmentVariable(ServerProperty, previousServer);
        }
    }

    [Fact]
    public async Task TestServerPriority()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient, _zlibClient),
            Config(Compress, _zlibServer, _brotliServer));
        AssertCompress(_zlibServer);
        AssertDecompress(_zlibClient);
        AssertNone(_brotliClient, _brotliServer);
    }

    [Fact]
    public async Task TestServerPriorityReverse()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient, _zlibClient),
            Config(Compress, _brotliServer, _zlibServer));
        AssertCompress(_brotliServer);
        AssertDecompress(_brotliClient);
        AssertNone(_zlibServer, _zlibClient);
    }

    [Fact]
    public async Task TestFailedNegotiation()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient, _zlibClient), Config(Compress, _zstdServer));
        AssertNone(_brotliClient, _zlibClient, _zstdServer);
    }

    [Fact]
    public async Task TestAlgoFailure()
    {
        RequireBoringSsl();
        var client = new WrongLengthAlgorithm();
        await Assert.ThrowsAnyAsync<AuthenticationException>(() =>
            RunCertCompressionTest(Config(Decompress, client), Config(Compress, _zlibServer)));
        AssertCompress(_zlibServer);
        AssertDecompress(client);
    }

    [Fact]
    public async Task TestAlgoException()
    {
        RequireBoringSsl();
        var client = new ThrowingAlgorithm();
        await Assert.ThrowsAnyAsync<AuthenticationException>(() =>
            RunCertCompressionTest(Config(Decompress, client), Config(Compress, _zlibServer)));
        AssertCompress(_zlibServer);
        AssertDecompress(client);
    }

    [Fact]
    public async Task TestTlsLessThan13()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient), Config(Compress, _brotliServer), "TLSv1.2");
        AssertNone(_brotliClient, _brotliServer);
    }

    [Fact]
    public void TestDuplicateAdd()
    {
        RequireBoringSsl();
        var client = OpenSslCertificateCompressionConfig.NewBuilder()
            .AddAlgorithm(_brotliClient, Decompress)
            .AddAlgorithm(_brotliClient, Compress)
            .Build();
        var server = OpenSslCertificateCompressionConfig.NewBuilder()
            .AddAlgorithm(_brotliServer, Compress)
            .AddAlgorithm(_brotliServer, Both)
            .Build();

        Assert.Throws<InvalidOperationException>(() => BuildClientContext(client));
        Assert.Throws<InvalidOperationException>(() => BuildServerContext(server));
    }

    [Fact]
    public void TestNotBoringAdd()
    {
        Assert.SkipUnless(OpenSsl.IsTlsv13Supported() && !OpenSsl.IsBoringSSL(), "Requires stock OpenSSL TLS 1.3.");
        Assert.Throws<NotSupportedException>(() => BuildClientContext(Config(Decompress, _brotliClient)));
        Assert.Throws<NotSupportedException>(() => BuildServerContext(Config(Compress, _brotliServer)));
    }

    [Fact]
    public async Task TestMaxCertificateListSmallLimitWithCompression()
    {
        RequireBoringSsl();
        await RunCertCompressionTest(Config(Decompress, _brotliClient), Config(Compress, _brotliServer),
            extensionSize: 6 * 1024, maxCertList: 4096);
        AssertCompress(_brotliServer);
        AssertDecompress(_brotliClient);
    }

    [Fact]
    public async Task TestMaxCertificateListLimitAboveFloorWithCompression()
    {
        RequireBoringSsl();
        await Assert.ThrowsAnyAsync<AuthenticationException>(() =>
            RunCertCompressionTest(Config(Decompress, _brotliClient), Config(Compress, _brotliServer),
                extensionSize: 20 * 1024, maxCertList: 4096));
        AssertCompress(_brotliServer);
        AssertNone(_brotliClient);
    }

    private static OpenSslCertificateCompressionConfig Config(OpenSslCertificateCompressionConfig.AlgorithmMode mode,
        params IOpenSslCertificateCompressionAlgorithm[] algorithms)
    {
        var builder = OpenSslCertificateCompressionConfig.NewBuilder();
        foreach (var algorithm in algorithms)
        {
            builder.AddAlgorithm(algorithm, mode);
        }

        return builder.Build();
    }

    private static SslContext BuildClientContext(OpenSslCertificateCompressionConfig config,
        string protocol = "TLSv1.3", int? maxCertList = null)
    {
        var builder = SslContextBuilder.ForClient()
            .SslProvider(SslProvider.OPENSSL)
            .Protocols(protocol)
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .Option(OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS, config);

        if (maxCertList.HasValue)
        {
            builder.Option(OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES, maxCertList.Value);
        }

        return builder.Build();
    }

    private SslContext BuildServerContext(OpenSslCertificateCompressionConfig config,
        string protocol = "TLSv1.3", int extensionSize = 0)
    {
        if (_certificate == null)
        {
            var bundle = extensionSize == 0
                ? new CertificateBuilder().Subject("cn=localhost").SetIsCertificateAuthority(true).BuildSelfSigned()
                : CreateLargeCertificate(extensionSize);
            _certificate = bundle.GetCertificate();
            _key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        }

        return SslContextBuilder.ForServer(_key, _certificate)
            .SslProvider(SslProvider.OPENSSL)
            .Protocols(protocol)
            .Option(OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS, config)
            .Build();
    }

    private static X509Bundle CreateLargeCertificate(int extensionSize)
    {
        byte[] extension = new byte[extensionSize];
        Random.Shared.NextBytes(extension);
        return new CertificateBuilder().Subject("cn=netty.io").Rsa2048()
            .SetIsCertificateAuthority(true)
            .SetKeyUsage(true, CertificateBuilder.KeyUsage.digitalSignature)
            .AddExtendedKeyUsageServerAuth()
            .AddExtensionOctetString("1.2.840.113635.100.6.2.1", false, extension)
            .BuildSelfSigned();
    }

    private async Task RunCertCompressionTest(OpenSslCertificateCompressionConfig clientConfig,
        OpenSslCertificateCompressionConfig serverConfig, string protocol = "TLSv1.3",
        int extensionSize = 0, int? maxCertList = null)
    {
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(LocalIoHandler.NewFactory());
        var clientPromise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverPromise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SslContext client = null;
        SslContext server = null;

        try
        {
            client = BuildClientContext(clientConfig, protocol, maxCertList);
            server = BuildServerContext(serverConfig, protocol, extensionSize);
            var sb = new ServerBootstrap();
            sb.Group(group).Channel<LocalServerChannel>()
                .ChildHandler(new CertCompressionTestChannelInitializer(serverPromise, server));
            var serverChannel = await sb.BindAsync(new LocalAddress(typeof(OpenSslCertificateCompressionTest)), token);

            var bootstrap = new Bootstrap();
            bootstrap.Group(group).Channel<LocalChannel>()
                .Handler(new CertCompressionTestChannelInitializer(clientPromise, client));
            var clientChannel = await bootstrap.ConnectAsync(serverChannel.LocalAddress(), token);

            var timeout = TimeSpan.FromSeconds(5);
            await Task.WhenAny(clientPromise.Task, Task.Delay(timeout, token));
            Assert.True(clientPromise.Task.IsCompleted, "client timeout");
            await Task.WhenAny(serverPromise.Task, Task.Delay(timeout, token));
            Assert.True(serverPromise.Task.IsCompleted, "server timeout");
            await clientPromise.Task;
            await serverPromise.Task;
            await clientChannel.CloseAsync(token);
            await serverChannel.CloseAsync(token);
        }
        finally
        {
            var shutdown = group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(10));
            ReferenceCountUtil.Release(client);
            ReferenceCountUtil.Release(server);
            await shutdown;
        }
    }

    private sealed class CertCompressionTestChannelInitializer(TaskCompletionSource promise, SslContext context)
        : ChannelInitializer<IChannel>
    {
        protected override void InitChannel(IChannel ch)
        {
            var pipeline = ch.Pipeline();
            pipeline.AddLast(context.NewHandler(ch.Alloc()));
            pipeline.AddLast(new HandshakeHandler(promise));
            pipeline.AddLast(new SilenceExceptionHandler()
                .MessageContains("CERT_DECOMPRESSION_FAILED")
                .MessageContains("TLSV1_ALERT_DECODE_ERROR"));
        }
    }

    private sealed class HandshakeHandler(TaskCompletionSource promise) : SimpleChannelInboundHandler<object>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, object msg)
        {
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent handshake)
            {
                if (handshake.IsSuccess())
                {
                    promise.TrySetResult();
                }
                else
                {
                    promise.TrySetException(handshake.Cause());
                }
            }

            ctx.FireUserEventTriggered(evt);
        }
    }

    private static void AssertCompress(TestCertCompressionAlgo algorithm)
    {
        Assert.True(algorithm.CompressCalled && !algorithm.DecompressCalled);
    }

    private static void AssertDecompress(TestCertCompressionAlgo algorithm)
    {
        Assert.True(!algorithm.CompressCalled && algorithm.DecompressCalled);
    }

    private static void AssertNone(params TestCertCompressionAlgo[] algorithms)
    {
        foreach (var algorithm in algorithms)
        {
            Assert.True(!algorithm.CompressCalled && !algorithm.DecompressCalled);
        }
    }

    private class TestCertCompressionAlgo(int algorithmId) : IOpenSslCertificateCompressionAlgorithm
    {
        private const int BasePaddingSize = 10;
        internal bool CompressCalled;
        internal bool DecompressCalled;

        public byte[] Compress(IOpenSslEngine engine, byte[] input)
        {
            CompressCalled = true;
            byte[] output = new byte[input.Length + BasePaddingSize + algorithmId];
            Array.Copy(input, 0, output, BasePaddingSize + algorithmId, input.Length);
            return output;
        }

        public virtual byte[] Decompress(IOpenSslEngine engine, int uncompressedLen, byte[] input)
        {
            DecompressCalled = true;
            byte[] output = new byte[input.Length - (BasePaddingSize + algorithmId)];
            Array.Copy(input, BasePaddingSize + algorithmId, output, 0, output.Length);
            return output;
        }

        public int AlgorithmId()
        {
            return algorithmId;
        }
    }

    private sealed class WrongLengthAlgorithm() : TestCertCompressionAlgo(TLS_EXT_CERT_COMPRESSION_ZLIB)
    {
        public override byte[] Decompress(IOpenSslEngine engine, int uncompressedLen, byte[] input)
        {
            DecompressCalled = true;
            return input;
        }
    }

    private sealed class ThrowingAlgorithm() : TestCertCompressionAlgo(TLS_EXT_CERT_COMPRESSION_ZLIB)
    {
        public override byte[] Decompress(IOpenSslEngine engine, int uncompressedLen, byte[] input)
        {
            DecompressCalled = true;
            throw new InvalidOperationException("broken");
        }
    }

    private sealed class TrackingZlibAlgorithm : IOpenSslCertificateCompressionAlgorithm
    {
        internal bool CompressCalled;
        internal bool DecompressCalled;

        public byte[] Compress(IOpenSslEngine engine, byte[] input)
        {
            CompressCalled = true;
            return ZlibCertificateCompressionAlgorithm.INSTANCE.Compress(engine, input);
        }

        public byte[] Decompress(IOpenSslEngine engine, int uncompressedLen, byte[] input)
        {
            DecompressCalled = true;
            return ZlibCertificateCompressionAlgorithm.INSTANCE.Decompress(engine, uncompressedLen, input);
        }

        public int AlgorithmId()
        {
            return ZlibCertificateCompressionAlgorithm.INSTANCE.AlgorithmId();
        }
    }
}
