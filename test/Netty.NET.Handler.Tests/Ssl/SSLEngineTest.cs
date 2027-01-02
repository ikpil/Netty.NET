/*
 * Copyright 2015 The Netty Project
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using AuthenticationException = System.Security.Authentication.AuthenticationException;
using AuthSslProtocols = System.Security.Authentication.SslProtocols;
using IOStream = System.IO.Stream;
using TlsFatalAlertReceived = Org.BouncyCastle.Tls.TlsFatalAlertReceived;

namespace Netty.NET.Handler.Tests.Ssl;

public abstract class SSLEngineTest : IAsyncLifetime
{
    private const string PRINCIPAL_NAME = "CN=e8ac02fa0d65a84219016045db8b05c485b4ecdf.netty.test";

    protected MessageReceiver serverReceiver;
    protected MessageReceiver clientReceiver;

    protected volatile Exception serverException;
    protected volatile Exception clientException;
    protected SslContext serverSslCtx;
    protected SslContext clientSslCtx;
    protected ServerBootstrap sb;
    protected Bootstrap cb;
    protected IChannel serverChannel;
    protected IChannel serverConnectedChannel;
    protected IChannel clientChannel;
    protected CountdownEvent serverLatch;
    protected CountdownEvent clientLatch;
    protected volatile Task<IChannel> serverSslHandshakeFuture;
    protected volatile Task<IChannel> clientSslHandshakeFuture;

    private static readonly Lazy<X509Bundle> CACHED_CERTIFICATE = new Lazy<X509Bundle>(NewSelfSignedCertificate);
    private static readonly Lazy<X509Bundle> ClientCertificateChain =
            new Lazy<X509Bundle>(NewClientCertificateChain);

    internal static X509Bundle NewSelfSignedCertificate()
    {
        return new CertificateBuilder()
                .SetIsCertificateAuthority(true)
                .Subject("CN=localhost")
                .Rsa2048()
                .BuildSelfSigned();
    }

    internal static X509Bundle GetCachedCertificate()
    {
        return CACHED_CERTIFICATE.Value;
    }

    public sealed class MessageReceiver
    {
        internal readonly BlockingCollection<ByteBuf> messages = new BlockingCollection<ByteBuf>();
        internal readonly ConcurrentQueue<IOnNextMessage> onNextMessages = new ConcurrentQueue<IOnNextMessage>();

        internal void MessageReceived(IChannelHandlerContext ctx, ByteBuf msg)
        {
            messages.Add(msg);

            if (onNextMessages.TryDequeue(out IOnNextMessage onNextMessage))
            {
                onNextMessage.MessageReceived(ctx, msg);
            }
        }
    }

    internal interface IOnNextMessage
    {
        void MessageReceived(IChannelHandlerContext ctx, ByteBuf msg);
    }

    protected sealed class MessageDelegatorChannelHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        private readonly MessageReceiver receiver;
        private readonly CountdownEvent latch;

        public MessageDelegatorChannelHandler(MessageReceiver receiver, CountdownEvent latch) : base(false)
        {
            this.receiver = receiver;
            this.latch = latch;
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            receiver.MessageReceived(ctx, msg);
            CountDown(latch);
        }
    }

    // The latches of this suite are counted down from more than one handler, so the check and the signal run under a
    // lock.
    protected static void CountDown(CountdownEvent latch)
    {
        lock (latch)
        {
            if (latch.CurrentCount > 0)
            {
                latch.Signal();
            }
        }
    }

    public enum BufferType
    {
        Direct,
        Heap,
        Mixed
    }

    public sealed class ProtocolCipherCombo
    {
        private static readonly ProtocolCipherCombo TLSV12 = new ProtocolCipherCombo(
                SslProtocols.TLS_v1_2, "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256");
        private static readonly ProtocolCipherCombo TLSV13 = new ProtocolCipherCombo(
                SslProtocols.TLS_v1_3, "TLS_AES_128_GCM_SHA256");
        internal readonly string protocol;
        internal readonly string cipher;

        private ProtocolCipherCombo(string protocol, string cipher)
        {
            this.protocol = protocol;
            this.cipher = cipher;
        }

        internal static ProtocolCipherCombo Tlsv12()
        {
            return TLSV12;
        }

        internal static ProtocolCipherCombo Tlsv13()
        {
            return TLSV13;
        }

        public override string ToString()
        {
            return "ProtocolCipherCombo{" +
                   "protocol='" + protocol + '\'' +
                   ", cipher='" + cipher + '\'' +
                   '}';
        }
    }

    public class SSLEngineTestParam
    {
        private readonly BufferType type;
        internal readonly ProtocolCipherCombo protocolCipherCombo;
        private readonly bool @delegate;

        internal SSLEngineTestParam(BufferType type, ProtocolCipherCombo protocolCipherCombo, bool @delegate)
        {
            this.type = type;
            this.protocolCipherCombo = protocolCipherCombo;
            this.@delegate = @delegate;
        }

        internal BufferType Type()
        {
            return type;
        }

        internal ProtocolCipherCombo Combo()
        {
            return protocolCipherCombo;
        }

        internal bool Delegate()
        {
            return @delegate;
        }

        internal IList<string> Protocols()
        {
            return new[] { protocolCipherCombo.protocol };
        }

        internal IList<string> Ciphers()
        {
            return new[] { protocolCipherCombo.cipher };
        }

        public override string ToString()
        {
            return "SslEngineTestParam{" +
                    "type=" + Type() +
                    ", protocolCipherCombo=" + Combo() +
                    ", delegate=" + (Delegate() ? "true" : "false") +
                    '}';
        }
    }

    public static TheoryData<SSLEngineTestParam> NewTestParams()
    {
        TheoryData<SSLEngineTestParam> @params = new TheoryData<SSLEngineTestParam>();
        bool tlsv13Supported = SslProvider.IsTlsv13Supported(SslProvider.JDK);

        foreach (BufferType type in Enum.GetValues<BufferType>())
        {
            @params.Add(new SSLEngineTestParam(type, ProtocolCipherCombo.Tlsv12(), false));

            if (tlsv13Supported)
            {
                @params.Add(new SSLEngineTestParam(type, ProtocolCipherCombo.Tlsv13(), false));
            }
        }

        return @params;
    }

    private sealed class TestByteBufAllocator : IByteBufAllocator
    {

        private readonly IByteBufAllocator allocator;
        private readonly BufferType type;

        internal TestByteBufAllocator(IByteBufAllocator allocator, BufferType type)
        {
            this.allocator = allocator;
            this.type = type;
        }

        public ByteBuf Buffer(int initialCapacity = 256, int maxCapacity = int.MaxValue)
        {
            switch (type)
            {
                case BufferType.Direct:
                    return allocator.DirectBuffer(initialCapacity, maxCapacity);
                case BufferType.Heap:
                    return allocator.HeapBuffer(initialCapacity, maxCapacity);
                case BufferType.Mixed:
                    return Random.Shared.Next(2) == 0 ?
                            allocator.DirectBuffer(initialCapacity, maxCapacity) :
                            allocator.HeapBuffer(initialCapacity, maxCapacity);
                default:
                    throw new UnreachableException("Unexpected buffer type: " + type);
            }
        }

        public ByteBuf IoBuffer(int initialCapacity = 256, int maxCapacity = int.MaxValue)
        {
            return allocator.IoBuffer(initialCapacity, maxCapacity);
        }

        public ByteBuf HeapBuffer(int initialCapacity = 256, int maxCapacity = int.MaxValue)
        {
            return allocator.HeapBuffer(initialCapacity, maxCapacity);
        }

        public ByteBuf DirectBuffer(int initialCapacity = 256, int maxCapacity = int.MaxValue)
        {
            return allocator.DirectBuffer(initialCapacity, maxCapacity);
        }

        public CompositeByteBuf CompositeBuffer(int maxNumComponents = 16)
        {
            switch (type)
            {
                case BufferType.Direct:
                    return allocator.CompositeDirectBuffer(maxNumComponents);
                case BufferType.Heap:
                    return allocator.CompositeHeapBuffer(maxNumComponents);
                case BufferType.Mixed:
                    return Random.Shared.Next(2) == 0 ?
                            allocator.CompositeDirectBuffer(maxNumComponents) :
                            allocator.CompositeHeapBuffer(maxNumComponents);
                default:
                    throw new UnreachableException("Unexpected buffer type: " + type);
            }
        }

        public CompositeByteBuf CompositeHeapBuffer(int maxNumComponents = 16)
        {
            return allocator.CompositeHeapBuffer(maxNumComponents);
        }

        public CompositeByteBuf CompositeDirectBuffer(int maxNumComponents = 16)
        {
            return allocator.CompositeDirectBuffer(maxNumComponents);
        }

        public bool IsDirectBufferPooled()
        {
            return allocator.IsDirectBufferPooled();
        }

        public int CalculateNewCapacity(int minNewCapacity, int maxCapacity)
        {
            return allocator.CalculateNewCapacity(minNewCapacity, maxCapacity);
        }
    }

    public ValueTask InitializeAsync()
    {
        Setup();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await TearDown();
    }

    public void Setup()
    {
        serverLatch = new CountdownEvent(1);
        clientLatch = new CountdownEvent(1);
        serverReceiver = new MessageReceiver();
        clientReceiver = new MessageReceiver();
    }

    public async Task TearDown()
    {
        Task clientCloseFuture = null;
        Task serverConnectedCloseFuture = null;
        Task serverCloseFuture = null;

        if (clientChannel != null)
        {
            clientCloseFuture = clientChannel.CloseAsync();
            clientChannel = null;
        }

        if (serverConnectedChannel != null)
        {
            serverConnectedCloseFuture = serverConnectedChannel.CloseAsync();
            serverConnectedChannel = null;
        }

        if (serverChannel != null)
        {
            serverCloseFuture = serverChannel.CloseAsync();
            serverChannel = null;
        }

        // We must wait for the Channel cleanup to finish. In the case if the ReferenceCountedOpenSslEngineTest
        // the ReferenceCountedOpenSslEngine depends upon the SslContext and so we must wait the cleanup the
        // SslContext to avoid JVM core dumps!
        //
        // See https://github.com/netty/netty/issues/5692
        if (clientCloseFuture != null)
        {
            await clientCloseFuture;
        }

        if (serverConnectedCloseFuture != null)
        {
            await serverConnectedCloseFuture;
        }

        if (serverCloseFuture != null)
        {
            await serverCloseFuture;
        }

        if (serverSslCtx != null)
        {
            CleanupServerSslContext(serverSslCtx);
            serverSslCtx = null;
        }

        if (clientSslCtx != null)
        {
            CleanupClientSslContext(clientSslCtx);
            clientSslCtx = null;
        }

        Task serverGroupShutdownFuture = null;
        Task serverChildGroupShutdownFuture = null;
        Task clientGroupShutdownFuture = null;

        if (sb != null)
        {
            serverGroupShutdownFuture = sb.Config().Group().ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
            serverChildGroupShutdownFuture = sb.Config().ChildGroup().ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
        }

        if (cb != null)
        {
            clientGroupShutdownFuture = cb.Config().Group().ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
        }

        if (serverGroupShutdownFuture != null)
        {
            await serverGroupShutdownFuture;
            await serverChildGroupShutdownFuture;
        }

        if (clientGroupShutdownFuture != null)
        {
            await clientGroupShutdownFuture;
        }

        serverException = null;
        clientException = null;
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestMutualAuthSameCerts(SSLEngineTestParam param)
    {
        await MySetupMutualAuth(param, ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"),
                ResourcesUtil.GetFile(GetType(), "test.crt"),
                null);
        await RunTest(null);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Exception cause = serverException;
        if (cause != null)
        {
            // CLR: throw cause rethrows the stored exception; ExceptionDispatchInfo keeps its original stack.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestMutualAuthSameCertChain(SSLEngineTestParam param)
    {
        X509Bundle server = GetCachedCertificate();

        X509Bundle client = ClientCertificateChain.Value;
        X509Certificate2[] clientChain = client.GetCertificatePath();
        X509Certificate2 rootCertificate = client.GetRootCertificate();
        X509Certificate2 issuerCertificate = clientChain[1];
        X509Certificate2 clientCertificate = clientChain[0];

        IList<string> ciphers = OperatingSystem.IsWindows() ? null : param.Ciphers();
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) server.GetKeyPair(), server.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Protocols(param.Protocols())
                        .Ciphers(ciphers)
                        .TrustManager(rootCertificate)
                        .ClientAuth(ClientAuth.REQUIRE)
                        .Build());
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .TrustManager(server.GetCertificate())
                .KeyManager((AsymmetricAlgorithm) client.GetKeyPair(), clientChain)
                .EndpointIdentificationAlgorithm(null)
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel channel = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        X509Certificate2[] peerCertificates = channel.Pipeline().Get<SslHandler>().PeerCertificates();
        Assert.Collection(peerCertificates,
                certificate => Assert.Equal(clientCertificate.RawData, certificate.RawData),
                certificate => Assert.Equal(issuerCertificate.RawData, certificate.RawData),
                certificate => Assert.Equal(rootCertificate.RawData, certificate.RawData));
    }

    private static X509Bundle NewClientCertificateChain()
    {
        // Windows caches intermediate CAs, so use a unique subject for each test run.
        string id = Guid.NewGuid().ToString("N");
        X509Bundle root = new CertificateBuilder()
                .Subject("CN=Netty Test Client Root " + id)
                .SetIsCertificateAuthority(true)
                .Rsa2048()
                .BuildSelfSigned();
        using AsymmetricAlgorithm rootKey = (AsymmetricAlgorithm) root.GetKeyPair();

        X509Bundle issuer = new CertificateBuilder()
                .Subject("CN=Netty Test Client Issuer " + id)
                .SetIsCertificateAuthority(true)
                .Rsa2048()
                .BuildIssuedBy(root);
        using AsymmetricAlgorithm issuerKey = (AsymmetricAlgorithm) issuer.GetKeyPair();

        return new CertificateBuilder()
                .Subject("CN=Netty Test Client " + id)
                .AddExtendedKeyUsageClientAuth()
                .Rsa2048()
                .BuildIssuedBy(issuer);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestMutualAuthDiffCerts(SSLEngineTestParam param)
    {
        FileInfo serverKeyFile =  ResourcesUtil.GetFile(GetType(), "test_encrypted.pem");
        FileInfo serverCrtFile = ResourcesUtil.GetFile(GetType(), "test.crt");
        string serverKeyPassword = "12345";
        FileInfo clientKeyFile = ResourcesUtil.GetFile(GetType(), "test2_encrypted.pem");
        FileInfo clientCrtFile = ResourcesUtil.GetFile(GetType(), "test2.crt");
        string clientKeyPassword = "12345";
        await MySetupMutualAuth(param, clientCrtFile, serverKeyFile, serverCrtFile, serverKeyPassword,
                          serverCrtFile, clientKeyFile, clientCrtFile, clientKeyPassword);
        await RunTest(null);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestMutualAuthDiffCertsServerFailure(SSLEngineTestParam param)
    {
        FileInfo serverKeyFile = ResourcesUtil.GetFile(GetType(), "test_encrypted.pem");
        FileInfo serverCrtFile = ResourcesUtil.GetFile(GetType(), "test.crt");
        string serverKeyPassword = "12345";
        FileInfo clientKeyFile = ResourcesUtil.GetFile(GetType(), "test2_encrypted.pem");
        FileInfo clientCrtFile = ResourcesUtil.GetFile(GetType(), "test2.crt");
        string clientKeyPassword = "12345";
        // Client trusts server but server only trusts itself
        await MySetupMutualAuth(param, serverCrtFile, serverKeyFile, serverCrtFile, serverKeyPassword,
                          serverCrtFile, clientKeyFile, clientCrtFile, clientKeyPassword);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.IsAssignableFrom<AuthenticationException>(serverException);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestMutualAuthDiffCertsClientFailure(SSLEngineTestParam param)
    {
        FileInfo serverKeyFile = ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem");
        FileInfo serverCrtFile = ResourcesUtil.GetFile(GetType(), "test.crt");
        string serverKeyPassword = null;
        FileInfo clientKeyFile = ResourcesUtil.GetFile(GetType(), "test2_unencrypted.pem");
        FileInfo clientCrtFile = ResourcesUtil.GetFile(GetType(), "test2.crt");
        string clientKeyPassword = null;
        // Server trusts client but client only trusts itself
        await MySetupMutualAuth(param, clientCrtFile, serverKeyFile, serverCrtFile, serverKeyPassword,
                          clientCrtFile, clientKeyFile, clientCrtFile, clientKeyPassword);
        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.IsAssignableFrom<AuthenticationException>(clientException);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCASucceedWithOptionalClientAuth(SSLEngineTestParam param)
    {
        return TestMutualAuthInvalidClientCertSucceed(param, ClientAuth.NONE);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCAFailWithOptionalClientAuth(SSLEngineTestParam param)
    {
        return TestMutualAuthClientCertFail(param, ClientAuth.OPTIONAL);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthInvalidIntermediateCAFailWithRequiredClientAuth(SSLEngineTestParam param)
    {
        return TestMutualAuthClientCertFail(param, ClientAuth.REQUIRE);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthValidClientCertChainTooLongFailOptionalClientAuth(SSLEngineTestParam param)
    {
        return TestMutualAuthValidClientCertChainTooLongFailOptionalClientAuth0(param);
    }

    protected virtual Task TestMutualAuthValidClientCertChainTooLongFailOptionalClientAuth0(SSLEngineTestParam param)
    {
        return TestMutualAuthClientCertFail(param, ClientAuth.OPTIONAL, "mutual_auth_client.p12", true);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public Task TestMutualAuthValidClientCertChainTooLongFailRequireClientAuth(SSLEngineTestParam param)
    {
        return TestMutualAuthValidClientCertChainTooLongFailRequireClientAuth0(param);
    }

    protected virtual Task TestMutualAuthValidClientCertChainTooLongFailRequireClientAuth0(SSLEngineTestParam param)
    {
        return TestMutualAuthClientCertFail(param, ClientAuth.REQUIRE, "mutual_auth_client.p12", true);
    }

    private static SslStreamCertificateContext NewKeyManagerFactory(byte[] keyStore, char[] password, SslProvider provider)
    {
        // Native TLS imports the test key into its own context. Schannel uses the persisted key handle.
        var flags = provider != SslProvider.JDK && OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable
            : X509KeyStorageFlags.DefaultKeySet;
        return SslContext.BuildKeyManagerFactory(keyStore, null, password, null, flags);
    }

    private byte[] LoadKeyStore(string name)
    {
        using (IOStream resourceAsStream = File.OpenRead(ResourcesUtil.GetFile(GetType(), name).FullName))
        {
            MemoryStream keyStore = new MemoryStream();
            resourceAsStream.CopyTo(keyStore);

            return keyStore.ToArray();
        }
    }

    private async Task TestMutualAuthInvalidClientCertSucceed(SSLEngineTestParam param, ClientAuth auth)
    {
        char[] password = "example".ToCharArray();
        byte[] serverKeyStore = LoadKeyStore("mutual_auth_server.p12");
        byte[] clientKeyStore = LoadKeyStore("mutual_auth_invalid_client.p12");
        SslStreamCertificateContext serverKeyManagerFactory = NewKeyManagerFactory(serverKeyStore, password, SslServerProvider());
        SslStreamCertificateContext clientKeyManagerFactory = NewKeyManagerFactory(clientKeyStore, password, SslClientProvider());
        FileInfo commonCertChain = ResourcesUtil.GetFile(GetType(), "mutual_auth_ca.pem");

        await MySetupMutualAuth(param, serverKeyManagerFactory, commonCertChain, clientKeyManagerFactory, commonCertChain,
                auth, false, false);
        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        RethrowIfNotNull(clientException);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        RethrowIfNotNull(serverException);
    }

    private Task TestMutualAuthClientCertFail(SSLEngineTestParam param, ClientAuth auth)
    {
        return TestMutualAuthClientCertFail(param, auth, "mutual_auth_invalid_client.p12", false);
    }

    private async Task TestMutualAuthClientCertFail(SSLEngineTestParam param, ClientAuth auth, string clientCert,
                                              bool serverInitEngine)
    {
        char[] password = "example".ToCharArray();
        byte[] serverKeyStore = LoadKeyStore("mutual_auth_server.p12");
        byte[] clientKeyStore = LoadKeyStore(clientCert);
        SslStreamCertificateContext serverKeyManagerFactory = NewKeyManagerFactory(serverKeyStore, password, SslServerProvider());
        SslStreamCertificateContext clientKeyManagerFactory = NewKeyManagerFactory(clientKeyStore, password, SslClientProvider());
        FileInfo commonCertChain = ResourcesUtil.GetFile(GetType(), "mutual_auth_ca.pem");

        await MySetupMutualAuth(param, serverKeyManagerFactory, commonCertChain, clientKeyManagerFactory, commonCertChain,
                          auth, true, serverInitEngine);
        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(MySetupMutualAuthServerIsValidClientException(clientException),
                "unexpected exception: " + clientException);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(MySetupMutualAuthServerIsValidServerException(serverException),
                "unexpected exception: " + serverException);
    }

    protected static bool CausedBySSLException(Exception cause)
    {
        Exception next = cause;

        do
        {
            if (next is AuthenticationException)
            {
                return true;
            }

            next = next.InnerException;
        } while (next != null);

        return false;
    }

    protected virtual bool MySetupMutualAuthServerIsValidServerException(Exception cause)
    {
        return MySetupMutualAuthServerIsValidException(cause);
    }

    protected virtual bool MySetupMutualAuthServerIsValidClientException(Exception cause)
    {
        return MySetupMutualAuthServerIsValidException(cause);
    }

    protected virtual bool MySetupMutualAuthServerIsValidException(Exception cause)
    {
        // As in TLSv1.3 the handshake is sent without an extra roundtrip an SSLException is valid as well.
        return cause is AuthenticationException || cause is ClosedChannelException;
    }

    protected virtual void MySetupMutualAuthServerInitSslHandler(SslHandler handler)
    {
    }

    protected async Task MySetupMutualAuth(SSLEngineTestParam param, SslStreamCertificateContext serverKMF,
                                     FileInfo serverTrustManager,
                                     SslStreamCertificateContext clientKMF, FileInfo clientTrustManager,
                                     ClientAuth clientAuth, bool failureExpected,
                                     bool serverInitEngine, RemoteCertificateValidationCallback clientValidator = null)
    {
        var serverBuilder = SslContextBuilder.ForServer(serverKMF)
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .SslProvider(SslServerProvider());

        if (clientValidator == null)
        {
            serverBuilder.TrustManager(serverTrustManager);
        }
        else
        {
            serverBuilder.TrustManager(clientValidator);
        }

        serverSslCtx = WrapContext(param, serverBuilder
                .ClientAuth(clientAuth)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .SessionTimeout(0).Build());

        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .SslProvider(SslClientProvider())
                .TrustManager(clientTrustManager)
                .KeyManager(clientKMF)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .EndpointIdentificationAlgorithm(null)
                .SessionTimeout(0).Build());

        serverConnectedChannel = null;
        sb = new ServerBootstrap();
        cb = new Bootstrap();

        sb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        sb.Channel<NioServerSocketChannel>();
        sb.ChildHandler(new MutualAuthKeyManagerServerInitializer(this, param, failureExpected, serverInitEngine));

        cb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        cb.Channel<NioSocketChannel>();
        cb.Handler(new MutualAuthKeyManagerClientInitializer(this, param, failureExpected));

        serverChannel = await sb.BindAsync(WildcardAddress(0), TestContext.Current.CancellationToken);
        int port = ((IPEndPoint) serverChannel.LocalAddress()).Port;

        Task<IChannel> ccf = cb.ConnectAsync(new IPEndPoint(NetUtil.LOCALHOST, port), TestContext.Current.CancellationToken);
        Assert.True(await AwaitUninterruptibly(ccf));
        clientChannel = ccf.Result;
    }

    private sealed class MutualAuthKeyManagerServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly bool failureExpected;
        private readonly bool serverInitEngine;

        internal MutualAuthKeyManagerServerInitializer(SSLEngineTest test, SSLEngineTestParam param,
                                                       bool failureExpected, bool serverInitEngine)
        {
            this.test = test;
            this.param = param;
            this.failureExpected = failureExpected;
            this.serverInitEngine = serverInitEngine;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));

            IChannelPipeline p = ch.Pipeline();
            SslHandler handler = test.serverSslCtx.NewHandler(ch.Alloc());

            if (serverInitEngine)
            {
                test.MySetupMutualAuthServerInitSslHandler(handler);
            }

            p.AddLast(handler);
            p.AddLast(new MessageDelegatorChannelHandler(test.serverReceiver, test.serverLatch));
            p.AddLast(new MutualAuthKeyManagerServerHandler(test, failureExpected));
            test.serverConnectedChannel = ch;
        }
    }

    private sealed class MutualAuthKeyManagerServerHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly bool failureExpected;

        internal MutualAuthKeyManagerServerHandler(SSLEngineTest test, bool failureExpected)
        {
            this.test = test;
            this.failureExpected = failureExpected;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                if (failureExpected)
                {
                    test.serverException = new InvalidOperationException("handshake complete. expected failure");
                }

                CountDown(test.serverLatch);
            }
            else if (evt is SslHandshakeCompletionEvent)
            {
                test.serverException = ((SslHandshakeCompletionEvent) evt).Cause();
                CountDown(test.serverLatch);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.serverException = cause.InnerException;
                CountDown(test.serverLatch);
            }
            else
            {
                test.serverException = cause;
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    private sealed class MutualAuthKeyManagerClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly bool failureExpected;

        internal MutualAuthKeyManagerClientInitializer(SSLEngineTest test, SSLEngineTestParam param,
                                                       bool failureExpected)
        {
            this.test = test;
            this.param = param;
            this.failureExpected = failureExpected;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));
            IChannelPipeline p = ch.Pipeline();

            SslHandler handler = test.clientSslCtx.NewHandler(ch.Alloc());
            p.AddLast(handler);
            p.AddLast(new MessageDelegatorChannelHandler(test.clientReceiver, test.clientLatch));
            p.AddLast(new MutualAuthKeyManagerClientHandler(test, failureExpected));
        }
    }

    private sealed class MutualAuthKeyManagerClientHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly bool failureExpected;
        private bool handshakeComplete;

        internal MutualAuthKeyManagerClientHandler(SSLEngineTest test, bool failureExpected)
        {
            this.test = test;
            this.failureExpected = failureExpected;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                handshakeComplete = true;

                // With TLS1.3 a mutal auth error will not be propagated as a handshake error most of the
                // time as the handshake needs NO extra roundtrip.
                if (!failureExpected)
                {
                    CountDown(test.clientLatch);
                }
            }
            else if (evt is SslHandshakeCompletionEvent)
            {
                test.clientException = ((SslHandshakeCompletionEvent) evt).Cause();
                CountDown(test.clientLatch);
            }
            else if (failureExpected && handshakeComplete && test.clientException == null &&
                     test.serverException is AuthenticationException &&
                     evt is SslCloseCompletionEvent close && close.Cause() is ClosedChannelException cause)
            {
                // SslStream can finish this handshake before the peer rejects the certificate.
                test.clientException = cause;
                CountDown(test.clientLatch);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.clientException = cause.InnerException;
                CountDown(test.clientLatch);
            }
            else
            {
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    // fail(message, cause) attaches the cause to the AssertionFailedError; Assert.Fail takes a message only, so the
    // cause is appended to it.
    protected static void RethrowIfNotNull(Exception error)
    {
        if (error != null)
        {
            Assert.Fail("Expected no error: " + error);
        }
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestClientHostnameValidationSuccess(SSLEngineTestParam param)
    {
        await MySetupClientHostnameValidation(param, ResourcesUtil.GetFile(GetType(),  "localhost_server.pem"),
                                        ResourcesUtil.GetFile(GetType(), "localhost_server.key"),
                                        ResourcesUtil.GetFile(GetType(), "mutual_auth_ca.pem"),
                                        false);
        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        RethrowIfNotNull(clientException);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        RethrowIfNotNull(serverException);
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestClientHostnameValidationFail(SSLEngineTestParam param)
    {
        Task clientWriteFuture =
            await MySetupClientHostnameValidation(param, ResourcesUtil.GetFile(GetType(),  "notlocalhost_server.pem"),
                                            ResourcesUtil.GetFile(GetType(), "notlocalhost_server.key"),
                                            ResourcesUtil.GetFile(GetType(), "mutual_auth_ca.pem"),
                                            true);
        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(MySetupMutualAuthServerIsValidClientException(clientException),
                "unexpected exception: " + clientException);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(MySetupMutualAuthServerIsValidServerException(serverException),
                "unexpected exception: " + serverException);

        // Verify that any pending writes are failed with the cached handshake exception and not a general SSLException.
        await AwaitUninterruptibly(clientWriteFuture);
        Exception actualCause = Cause(clientWriteFuture);
        Assert.Same(clientException, actualCause);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesHostname(SSLEngineTestParam param)
    {
        return VerifyHostnameWithTrustManager(param, false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestUsingX509TrustManagerVerifiesSNIHostname(SSLEngineTestParam param)
    {
        return VerifyHostnameWithTrustManager(param, true, TestContext.Current.CancellationToken);
    }

    internal async Task VerifyHostnameWithTrustManager(SSLEngineTestParam param, bool useSni,
        CancellationToken cancellationToken)
    {
        const string fqdn = "something.netty.io";
        X509Bundle cert = new CertificateBuilder()
                .Subject("CN=" + fqdn)
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();

        using X509Certificate2 certificate = cert.GetCertificate();
        using AsymmetricAlgorithm key = (AsymmetricAlgorithm) cert.GetKeyPair();

        SslPolicyErrors policyErrors = SslPolicyErrors.None;
        SslContextBuilder clientBuilder = SslContextBuilder.ForClient()
                .TrustManager((_, _, _, errors) =>
                {
                    // Trust the certificate chain and keep SslStream's host name validation.
                    policyErrors = errors;
                    return (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None;
                })
                .SslProvider(SslClientProvider())
                .EndpointIdentificationAlgorithm("HTTPS");

        if (useSni)
        {
            clientBuilder.ServerName(fqdn);
        }

        SslContext clientContext = WrapContext(param, clientBuilder.Build());
        SslContext serverContext = WrapContext(param, SslContextBuilder.ForServer(key, cert.GetCertificatePath())
                .SslProvider(SslServerProvider())
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext, "127.0.0.1", 1234);

        if (useSni)
        {
            await clientSslHandshakeFuture.WaitAsync(cancellationToken);
            await serverSslHandshakeFuture.WaitAsync(cancellationToken);
        }
        else
        {
            await Assert.ThrowsAnyAsync<AuthenticationException>(
                    () => clientSslHandshakeFuture.WaitAsync(cancellationToken));
        }

        Assert.Equal(!useSni, (policyErrors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0);
    }

    private async Task<Task> MySetupClientHostnameValidation(SSLEngineTestParam param, FileInfo serverCrtFile,
                                                         FileInfo serverKeyFile,
                                                         FileInfo clientTrustCrtFile,
                                                         bool failureExpected)
    {
        string expectedHost = "localhost";
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(serverCrtFile, serverKeyFile, null)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .SessionTimeout(0)
                .Build());

        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .TrustManager(clientTrustCrtFile)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .SessionTimeout(0)
                .EndpointIdentificationAlgorithm("HTTPS")
                .Build());

        serverConnectedChannel = null;
        sb = new ServerBootstrap();
        cb = new Bootstrap();

        sb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        sb.Channel<NioServerSocketChannel>();
        sb.ChildHandler(new HostnameValidationServerInitializer(this, param, failureExpected));

        TaskCompletionSource clientWritePromise = new TaskCompletionSource();
        cb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        cb.Channel<NioSocketChannel>();
        cb.Handler(new HostnameValidationClientInitializer(this, param, expectedHost, failureExpected,
                clientWritePromise));

        serverChannel = await sb.BindAsync(expectedHost, 0, TestContext.Current.CancellationToken);
        int port = ((IPEndPoint) serverChannel.LocalAddress()).Port;

        Task<IChannel> ccf = cb.ConnectAsync(expectedHost, port, TestContext.Current.CancellationToken);
        Assert.True(await AwaitUninterruptibly(ccf));
        clientChannel = ccf.Result;
        return clientWritePromise.Task;
    }

    private sealed class HostnameValidationServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly bool failureExpected;

        internal HostnameValidationServerInitializer(SSLEngineTest test, SSLEngineTestParam param, bool failureExpected)
        {
            this.test = test;
            this.param = param;
            this.failureExpected = failureExpected;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));
            IChannelPipeline p = ch.Pipeline();

            SslHandler handler = test.serverSslCtx.NewHandler(ch.Alloc());
            p.AddLast(handler);
            p.AddLast(new MessageDelegatorChannelHandler(test.serverReceiver, test.serverLatch));
            p.AddLast(new HostnameValidationServerHandler(test, failureExpected));
            p.AddLast(new SilenceExceptionHandler()
                    .MessageContains("Received fatal alert: internal_error"));
            test.serverConnectedChannel = ch;
        }
    }

    private sealed class HostnameValidationServerHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly bool failureExpected;
        private bool handshakeComplete;

        internal HostnameValidationServerHandler(SSLEngineTest test, bool failureExpected)
        {
            this.test = test;
            this.failureExpected = failureExpected;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                handshakeComplete = true;

                if (failureExpected)
                {
                    // SslStream validates the remote certificate after the handshake exchange, so the server can
                    // finish its handshake before the client rejects the certificate.
                    ctx.FireUserEventTriggered(evt);
                    return;
                }

                CountDown(test.serverLatch);
            }
            else if (evt is SslHandshakeCompletionEvent)
            {
                test.serverException = ((SslHandshakeCompletionEvent) evt).Cause();
                CountDown(test.serverLatch);
            }
            else if (failureExpected && handshakeComplete && test.serverException == null &&
                     test.clientException is AuthenticationException &&
                     evt is SslCloseCompletionEvent close && close.Cause() is ClosedChannelException cause)
            {
                // SslStream can finish this handshake before the peer rejects the certificate.
                test.serverException = cause;
                CountDown(test.serverLatch);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.serverException = cause.InnerException;
                CountDown(test.serverLatch);
            }
            else
            {
                test.serverException = cause;
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    private sealed class HostnameValidationClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly string expectedHost;
        private readonly bool failureExpected;
        private readonly TaskCompletionSource clientWritePromise;

        internal HostnameValidationClientInitializer(SSLEngineTest test, SSLEngineTestParam param, string expectedHost,
                                                     bool failureExpected, TaskCompletionSource clientWritePromise)
        {
            this.test = test;
            this.param = param;
            this.expectedHost = expectedHost;
            this.failureExpected = failureExpected;
            this.clientWritePromise = clientWritePromise;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));
            IChannelPipeline p = ch.Pipeline();

            SslHandler sslHandler = test.clientSslCtx.NewHandler(ch.Alloc(), expectedHost, 0);

            // CLR: engine().getSSLParameters()/setSSLParameters(parameters) are the SslStream options that NewHandler
            // created for this handler; SslHandler keeps them private (only the SslStream is reachable, through the
            // internal Engine(), and its TargetHostName is only set when the handshake starts), so the endpoint
            // identification algorithm "HTTPS" is set on the client context (see MySetupClientHostnameValidation) and the
            // SNI host name check of getServerNames() has no counterpart here. Its branch does not run in the source
            // either: "localhost" has no dot, so it is no valid SNI host name, which is checked instead.
            Assert.False(SslUtils.IsValidHostNameForSNI(expectedHost));
            p.AddLast(sslHandler);
            p.AddLast(new MessageDelegatorChannelHandler(test.clientReceiver, test.clientLatch));
            p.AddLast(new HostnameValidationClientHandler(test, failureExpected, clientWritePromise));
        }
    }

    private sealed class HostnameValidationClientHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly bool failureExpected;
        private readonly TaskCompletionSource clientWritePromise;

        internal HostnameValidationClientHandler(SSLEngineTest test, bool failureExpected,
                                                 TaskCompletionSource clientWritePromise)
        {
            this.test = test;
            this.failureExpected = failureExpected;
            this.clientWritePromise = clientWritePromise;
        }

        public override void HandlerAdded(IChannelHandlerContext ctx)
        {
            // Only write if there is a failure expected. We don't actually care about the write going
            // through we just want to verify the local failure condition. This way we don't have to worry
            // about verifying the payload and releasing the content on the server side.
            if (failureExpected)
            {
                Task f = ctx.WriteAsync(ctx.Alloc().Buffer(1).WriteByte(1));
                Cascade(f, clientWritePromise);
            }
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                if (failureExpected)
                {
                    test.clientException = new InvalidOperationException("handshake complete. expected failure");
                }

                CountDown(test.clientLatch);
            }
            else if (evt is SslHandshakeCompletionEvent)
            {
                test.clientException = ((SslHandshakeCompletionEvent) evt).Cause();
                CountDown(test.clientLatch);
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.clientException = cause.InnerException;
                CountDown(test.clientLatch);
            }
            else
            {
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    // The Task continuation runs synchronously when the write completes.
    private static void Cascade(Task future, TaskCompletionSource promise)
    {
        _ = future.ContinueWith(static (f, state) =>
        {
            TaskCompletionSource p = (TaskCompletionSource) state;

            if (f.IsCanceled)
            {
                p.TrySetCanceled();
            }
            else if (f.IsFaulted)
            {
                p.TrySetException(f.Exception.InnerException);
            }
            else
            {
                p.TrySetResult();
            }
        }, promise, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    protected static async Task<bool> AwaitUninterruptibly(Task future)
    {
        await future.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return future.IsCompletedSuccessfully;
    }

    protected static Exception Cause(Task future)
    {
        if (future.IsCanceled)
        {
            return new TaskCanceledException(future);
        }

        return future.Exception?.InnerException;
    }

    // Future.await(timeout, unit): true when the future completed in time, whatever its outcome.
    private static async Task<bool> Await(Task future, TimeSpan timeout)
    {
        return await Task.WhenAny(future, Task.Delay(timeout)) == future;
    }

    private Task MySetupMutualAuth(SSLEngineTestParam param, FileInfo keyFile, FileInfo crtFile, string keyPassword)
    {
        return MySetupMutualAuth(param, crtFile, keyFile, crtFile, keyPassword, crtFile, keyFile, crtFile, keyPassword);
    }

    // SslStream has no member for the session id, the application buffer size, the creation/last access times,
    // isValid() or the deprecated javax getPeerCertificateChain() (which throws UnsupportedOperationException on Java
    // 15+, JDK-8241039), so those checks have no counterpart. SslStream applies no cipher suite order of its own (the
    // operating system chooses; no CipherSuitesPolicy is set, docs/handler-ssl-design.md), so the negotiated suite is
    // checked against the cipher suites the context enables.
    private void VerifySSLSessionForMutualAuth(
            SSLEngineTestParam param, SslStream session, FileInfo certFile, string principalName)
    {
        Assert.Equal(principalName, session.LocalCertificate.Subject);
        Assert.Equal(principalName, session.RemoteCertificate.Subject);
        Assert.Contains(session.NegotiatedCipherSuite.ToString(), serverSslCtx.CipherSuites());
        Assert.Equal(param.Combo().protocol, ProtocolName(session.SslProtocol));

        byte[] certBytes = X509CertificateLoader.LoadCertificate(File.ReadAllBytes(certFile.FullName)).RawData;

        // Verify session
        Assert.NotNull(session.RemoteCertificate);
        Assert.Equal(certBytes, session.RemoteCertificate.GetRawCertData());

        // CLR: getPeerCertificateChain() (javax, deprecated for removal) has no SslStream counterpart; the source accepts
        // its UnsupportedOperationException on Java 15+:
        // See https://bugs.openjdk.java.net/browse/JDK-8241039

        Assert.NotNull(session.LocalCertificate);
        Assert.Equal(certBytes, session.LocalCertificate.GetRawCertData());
    }

    internal static string ProtocolName(AuthSslProtocols protocol)
    {
        switch (protocol)
        {
            case AuthSslProtocols.Tls13:
                return SslProtocols.TLS_v1_3;
            case AuthSslProtocols.Tls12:
                return SslProtocols.TLS_v1_2;
            default:
                return protocol.ToString();
        }
    }

    private async Task MySetupMutualAuth(SSLEngineTestParam param,
            FileInfo servertTrustCrtFile, FileInfo serverKeyFile, FileInfo serverCrtFile, string serverKeyPassword,
            FileInfo clientTrustCrtFile, FileInfo clientKeyFile, FileInfo clientCrtFile, string clientKeyPassword)
    {
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(serverCrtFile, serverKeyFile, serverKeyPassword)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .TrustManager(servertTrustCrtFile)
                .ClientAuth(ClientAuth.REQUIRE)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .SessionTimeout(0).Build());
        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .TrustManager(clientTrustCrtFile)
                .KeyManager(clientCrtFile, clientKeyFile, clientKeyPassword)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .EndpointIdentificationAlgorithm(null)
                .SessionTimeout(0).Build());

        serverConnectedChannel = null;
        sb = new ServerBootstrap();
        cb = new Bootstrap();

        sb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        sb.Channel<NioServerSocketChannel>();
        sb.ChildHandler(new MutualAuthServerInitializer(this, param, serverCrtFile));

        cb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        cb.Channel<NioSocketChannel>();
        cb.Handler(new MutualAuthClientInitializer(this, param, clientCrtFile));

        serverChannel = await sb.BindAsync(WildcardAddress(0), TestContext.Current.CancellationToken);
        int port = ((IPEndPoint) serverChannel.LocalAddress()).Port;

        Task<IChannel> ccf = cb.ConnectAsync(new IPEndPoint(NetUtil.LOCALHOST, port), TestContext.Current.CancellationToken);
        Assert.True(await AwaitUninterruptibly(ccf));
        clientChannel = ccf.Result;
    }

    private sealed class MutualAuthServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly FileInfo serverCrtFile;

        internal MutualAuthServerInitializer(SSLEngineTest test, SSLEngineTestParam param, FileInfo serverCrtFile)
        {
            this.test = test;
            this.param = param;
            this.serverCrtFile = serverCrtFile;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));

            IChannelPipeline p = ch.Pipeline();
            SslHandler handler = test.serverSslCtx.NewHandler(ch.Alloc());
            SslStream engine = handler.Engine();

            p.AddLast(handler);
            p.AddLast(new MessageDelegatorChannelHandler(test.serverReceiver, test.serverLatch));
            p.AddLast(new MutualAuthServerHandler(test, param, engine, serverCrtFile));
            p.AddLast(new SilenceExceptionHandler()
                    .MessageContains("Received fatal alert: internal_error"));
            test.serverConnectedChannel = ch;
        }
    }

    private sealed class MutualAuthServerHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly SslStream engine;
        private readonly FileInfo serverCrtFile;

        internal MutualAuthServerHandler(SSLEngineTest test, SSLEngineTestParam param, SslStream engine,
                                         FileInfo serverCrtFile)
        {
            this.test = test;
            this.param = param;
            this.engine = engine;
            this.serverCrtFile = serverCrtFile;
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.serverException = cause.InnerException;
                CountDown(test.serverLatch);
            }
            else
            {
                test.serverException = cause;
                ctx.FireExceptionCaught(cause);
            }
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                try
                {
                    test.VerifySSLSessionForMutualAuth(
                            param, engine, serverCrtFile, PRINCIPAL_NAME);
                }
                catch (Exception cause)
                {
                    test.serverException = cause;
                }
            }
        }
    }

    private sealed class MutualAuthClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly FileInfo clientCrtFile;

        internal MutualAuthClientInitializer(SSLEngineTest test, SSLEngineTestParam param, FileInfo clientCrtFile)
        {
            this.test = test;
            this.param = param;
            this.clientCrtFile = clientCrtFile;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));

            SslHandler handler = test.clientSslCtx.NewHandler(ch.Alloc());

            IChannelPipeline p = ch.Pipeline();
            p.AddLast(handler);
            p.AddLast(new MessageDelegatorChannelHandler(test.clientReceiver, test.clientLatch));
            p.AddLast(new MutualAuthClientHandler(test, param, handler, clientCrtFile));
            p.AddLast(new SilenceExceptionHandler()
                    .MessageContains("TLSV1_ALERT_CERTIFICATE_REQUIRED"));
        }
    }

    private sealed class MutualAuthClientHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;
        private readonly SslHandler handler;
        private readonly FileInfo clientCrtFile;

        internal MutualAuthClientHandler(SSLEngineTest test, SSLEngineTestParam param, SslHandler handler,
                                         FileInfo clientCrtFile)
        {
            this.test = test;
            this.param = param;
            this.handler = handler;
            this.clientCrtFile = clientCrtFile;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt == SslHandshakeCompletionEvent.SUCCESS)
            {
                try
                {
                    test.VerifySSLSessionForMutualAuth(
                            param, handler.Engine(), clientCrtFile, PRINCIPAL_NAME);
                }
                catch (Exception cause)
                {
                    test.clientException = cause;
                }
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.clientException = cause.InnerException;
                CountDown(test.clientLatch);
            }
            else
            {
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    protected virtual async Task RunTest(string expectedApplicationProtocol)
    {
        ByteBuf clientMessage = Unpooled.CopiedBuffer(Encoding.UTF8.GetBytes("I am a client"));
        ByteBuf serverMessage = Unpooled.CopiedBuffer(Encoding.UTF8.GetBytes("I am a server"));

        try
        {
            await WriteAndVerifyReceived(clientMessage.Retain(), clientChannel, serverLatch, serverReceiver);
            await WriteAndVerifyReceived(serverMessage.Retain(), serverConnectedChannel, clientLatch, clientReceiver);
            VerifyApplicationLevelProtocol(clientChannel, expectedApplicationProtocol);
            VerifyApplicationLevelProtocol(serverConnectedChannel, expectedApplicationProtocol);
        }
        finally
        {
            clientMessage.Release();
            serverMessage.Release();
        }
    }

    // CLR: the JDK 9 ALPN accessor of JdkAlpnSslEngine (jvm-only-replaced) is SslStream.NegotiatedApplicationProtocol,
    // "The negotiated application protocol in TLS handshake"
    // (https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream?view=net-10.0), whose protocol bytes
    // are the UTF-8 name (empty when nothing was negotiated, as getApplicationProtocol() returns ""); every engine of this
    // port is an SslStream, so the instanceof check has no counterpart.
    private static void VerifyApplicationLevelProtocol(IChannel channel, string expectedApplicationProtocol)
    {
        SslHandler handler = channel.Pipeline().Get<SslHandler>();
        Assert.NotNull(handler);
        string appProto = handler.ApplicationProtocol();
        Assert.Equal(expectedApplicationProtocol, appProto);

        SslStream engine = handler.Engine();
        // Also verify the Java9 exposed method.
        Assert.Equal(expectedApplicationProtocol == null ? StringUtil.EMPTY_STRING : expectedApplicationProtocol,
                Encoding.UTF8.GetString(engine.NegotiatedApplicationProtocol.Protocol.Span));
    }

    private static async Task WriteAndVerifyReceived(ByteBuf message, IChannel sendChannel,
                                                     CountdownEvent receiverLatch, MessageReceiver receiver)
    {
        ByteBuf buf = null;

        try
        {
            Assert.True(await Await(sendChannel.WriteAndFlushAsync(message.Duplicate()), TimeSpan.FromSeconds(10)));
            receiverLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.NotEmpty(receiver.messages);

            buf = Unpooled.Buffer();
            ByteBuf buffer = receiver.messages.Take();

            for (;;)
            {
                buf.WriteBytes(buffer);
                buffer.Release();

                if (buf.ReadableBytes() < message.ReadableBytes())
                {
                    if (!receiver.messages.TryTake(out buffer, TimeSpan.FromSeconds(1)))
                    {
                        break;
                    }
                }
                else
                {
                    break;
                }
            }

            Assert.Equal(message, buf);
        }
        finally
        {
            if (buf != null)
            {
                buf.Release();

                while (receiver.messages.TryTake(out ByteBuf data))
                {
                    data.Release();
                }
            }
        }
    }

    protected abstract SslProvider SslClientProvider();

    protected abstract SslProvider SslServerProvider();

    /**
     * Called from the test cleanup code and can be used to release the {@code ctx} if it must be done manually.
     */
    protected virtual void CleanupClientSslContext(SslContext ctx)
    {
        ReferenceCountUtil.Release(ctx);
    }

    /**
     * Called from the test cleanup code and can be used to release the {@code ctx} if it must be done manually.
     */
    protected virtual void CleanupServerSslContext(SslContext ctx)
    {
        ReferenceCountUtil.Release(ctx);
    }

    protected Task SetupHandlers(SSLEngineTestParam param, ApplicationProtocolConfig apn)
    {
        return SetupHandlers(param, apn, apn);
    }

    protected Task SetupHandlers(SSLEngineTestParam param,
                                 ApplicationProtocolConfig serverApn, ApplicationProtocolConfig clientApn)
    {
        X509Bundle ssc = GetCachedCertificate();

        SslContextBuilder serverCtxBuilder = SslContextBuilder.ForServer(ssc.ToTempCertChainPem(),
                        ssc.ToTempPrivateKeyPem(), null)
                .SslProvider(SslServerProvider())
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .ApplicationProtocolConfig(serverApn)
                .SessionCacheSize(0)
                .SessionTimeout(0);

        if (serverApn.NegotiationProtocol() == ApplicationProtocolConfig.Protocol.NPN ||
                serverApn.NegotiationProtocol() == ApplicationProtocolConfig.Protocol.NPN_AND_ALPN)
        {
            // NPN is not really well supported with TLSv1.3 so force to use TLSv1.2
            // See https://github.com/openssl/openssl/issues/3665
            serverCtxBuilder.Protocols(SslProtocols.TLS_v1_2);
        }

        SslContextBuilder clientCtxBuilder = SslContextBuilder.ForClient()
                .SslProvider(SslClientProvider())
                .ApplicationProtocolConfig(clientApn)
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
                .SessionCacheSize(0)
                .SessionTimeout(0);

        if (clientApn.NegotiationProtocol() == ApplicationProtocolConfig.Protocol.NPN ||
                clientApn.NegotiationProtocol() == ApplicationProtocolConfig.Protocol.NPN_AND_ALPN)
        {
            // NPN is not really well supported with TLSv1.3 so force to use TLSv1.2
            // See https://github.com/openssl/openssl/issues/3665
            clientCtxBuilder.Protocols(SslProtocols.TLS_v1_2);
        }

        return SetupHandlers(param.Type(), param.Delegate(),
                WrapContext(param, serverCtxBuilder.Build()), WrapContext(param, clientCtxBuilder.Build()));
    }

    protected async Task SetupHandlers(BufferType type, bool @delegate,
            SslContext serverCtx, SslContext clientCtx, string host = null, int port = 0)
    {
        serverSslCtx = serverCtx;
        clientSslCtx = clientCtx;

        await SetupServer(type, @delegate);

        SetupClient(type, @delegate, host, port);

        Task<IChannel> ccf = cb.ConnectAsync(ConnectAddress(serverChannel.LocalAddress()), TestContext.Current.CancellationToken);
        await ccf;
        Assert.True(ccf.IsCompletedSuccessfully);
        clientChannel = ccf.Result;
    }

    // CLR: new InetSocketAddress(0) is the wildcard address 0.0.0.0, which the JDK binds as the IPv6 wildcard on a
    // dual-stack socket (net_util_md.c NET_InetAddressToSockaddr: for INADDR_ANY "we would always prefer IPv6 wildcard
    // address", https://raw.githubusercontent.com/openjdk/jdk17u/master/src/java.base/unix/native/libnet/net_util_md.c),
    // so the server accepts the IPv6 NetUtil.LOCALHOST the client connects to. The Transport server socket is an IPv6
    // dual-mode socket when the OS supports IPv6 (NioSocketChannel.NewIpChannel), where IPAddress.Any would only accept
    // IPv4 peers, so the wildcard is IPv6Any there.
    private static IPEndPoint WildcardAddress(int port)
    {
        return new IPEndPoint(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, port);
    }

    // CLR: the server is bound to the wildcard address, and the source connects the client to serverChannel's local
    // address; the JDK replaces a wildcard remote address with the loopback address (SocketChannelImpl.checkRemote: "if
    // (address.isAnyLocalAddress())" returns an InetSocketAddress of Net.inet4LoopbackAddress()/inet6LoopbackAddress(),
    // https://raw.githubusercontent.com/openjdk/jdk17u/master/src/java.base/share/classes/sun/nio/ch/SocketChannelImpl.java),
    // while a CLR socket cannot connect to 0.0.0.0 on Windows, so the same replacement is made here (as
    // test/Netty.NET.Handler.Tests/Flow/FlowControlHandlerTest.cs does).
    private static EndPoint ConnectAddress(EndPoint address)
    {
        IPEndPoint endPoint = (IPEndPoint) address;
        if (endPoint.Address.Equals(IPAddress.Any))
        {
            return new IPEndPoint(IPAddress.Loopback, endPoint.Port);
        }
        if (endPoint.Address.Equals(IPAddress.IPv6Any))
        {
            return new IPEndPoint(IPAddress.IPv6Loopback, endPoint.Port);
        }

        return address;
    }

    private bool _checkInitialSession;

    private async Task SetupServer(BufferType type, bool @delegate)
    {
        serverConnectedChannel = null;
        sb = new ServerBootstrap();
        sb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        sb.Channel<NioServerSocketChannel>();
        sb.ChildHandler(new SetupServerInitializer(this, type));

        serverChannel = await sb.BindAsync(WildcardAddress(0), TestContext.Current.CancellationToken);
    }

    private sealed class SetupServerInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly BufferType type;

        internal SetupServerInitializer(SSLEngineTest test, BufferType type)
        {
            this.test = test;
            this.type = type;
        }

        protected override void InitChannel(IChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), type));

            IChannelPipeline p = ch.Pipeline();

            SslHandler sslHandler = test.serverSslCtx.NewHandler(ch.Alloc());
            if (test._checkInitialSession)
            {
                sslHandler.OpenSslEngine()?.GetSession().PutValue("key", true);
            }

            test.serverSslHandshakeFuture = sslHandler.HandshakeTask();
            p.AddLast(sslHandler);
            p.AddLast(new MessageDelegatorChannelHandler(test.serverReceiver, test.serverLatch));
            p.AddLast(new SetupServerHandler(test));
            test.serverConnectedChannel = ch;
        }
    }

    private sealed class SetupServerHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;

        internal SetupServerHandler(SSLEngineTest test)
        {
            this.test = test;
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.serverException = cause.InnerException;
                CountDown(test.serverLatch);
            }
            else
            {
                ctx.FireExceptionCaught(cause);
            }
        }
    }

    private void SetupClient(BufferType type, bool @delegate, string host, int port)
    {
        cb = new Bootstrap();
        cb.Group(new MultiThreadIoEventLoopGroup(NioIoHandler.NewFactory()));
        cb.Channel<NioSocketChannel>();
        cb.Handler(new SetupClientInitializer(this, type, host, port));
    }

    private sealed class SetupClientInitializer : ChannelInitializer<IChannel>
    {
        private readonly SSLEngineTest test;
        private readonly BufferType type;
        private readonly string host;
        private readonly int port;

        internal SetupClientInitializer(SSLEngineTest test, BufferType type, string host, int port)
        {
            this.test = test;
            this.type = type;
            this.host = host;
            this.port = port;
        }

        protected override void InitChannel(IChannel ch)
        {
            TestByteBufAllocator alloc = new TestByteBufAllocator(ch.Config().GetAllocator(), type);
            ch.Config().SetAllocator(alloc);

            IChannelPipeline p = ch.Pipeline();

            SslHandler sslHandler = host != null ? test.clientSslCtx.NewHandler(alloc, host, port) :
                    test.clientSslCtx.NewHandler(alloc);
            if (test._checkInitialSession)
            {
                sslHandler.OpenSslEngine()?.GetSession().PutValue("key", true);
            }

            test.clientSslHandshakeFuture = sslHandler.HandshakeTask();

            p.AddLast(sslHandler);
            p.AddLast(new MessageDelegatorChannelHandler(test.clientReceiver, test.clientLatch));
            p.AddLast(new SetupClientHandler(test));
        }
    }

    private sealed class SetupClientHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;

        internal SetupClientHandler(SSLEngineTest test)
        {
            this.test = test;
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (cause.InnerException is AuthenticationException)
            {
                test.clientException = cause.InnerException;
                CountDown(test.clientLatch);
            }
            else
            {
                ctx.FireExceptionCaught(cause);
            }
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            CountDown(test.clientLatch);
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task ClientInitiatedRenegotiationWithFatalAlertDoesNotInfiniteLoopServer(SSLEngineTestParam param)
    {
        // The contexts enable param.ciphers(), which needs a CipherSuitesPolicy: Windows has none, and
        // SslContext.NewHandler throws PlatformNotSupportedException there.
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("CipherSuitesPolicy is not supported on Windows (docs/handler-ssl-design.md); the contexts of " +
                        "this test configure cipher suites.");
        }

        X509Bundle ssc = GetCachedCertificate();
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(ssc.ToTempCertChainPem(), ssc.ToTempPrivateKeyPem())
                                        .SslProvider(SslServerProvider())
                                        .Protocols(param.Protocols())
                                        .Ciphers(param.Ciphers())
                                        .Build());
        sb = new ServerBootstrap()
                .Group(new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory()))
                .Channel<NioServerSocketChannel>()
                .ChildHandler(new RenegotiationServerInitializer(this, param));

        serverChannel = await sb.BindAsync(WildcardAddress(0), TestContext.Current.CancellationToken);

        // CLR: SslProvider.JDK is the only provider. The client renegotiation of SslHandler fails at once with
        // NotSupportedException (SslStream renegotiates only as a server, NegotiateClientCertificateAsync), which fails
        // the renegotiation handshake and closes the client, so the server sees the channel become inactive without a
        // renegotiation loop (measured with the cipher suites left out: inactive within 15 ms for all six parameters).
        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                                        // OpenSslEngine doesn't support renegotiation on client side
                                        .SslProvider(SslProvider.JDK)
                                        .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                                        .Protocols(param.Protocols())
                                        .Ciphers(param.Ciphers())
                                        .Build());

        cb = new Bootstrap();
        cb.Group(new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory()))
                .Channel<NioSocketChannel>()
                .Handler(new RenegotiationClientInitializer(this, param));

        Task<IChannel> ccf = cb.ConnectAsync(ConnectAddress(serverChannel.LocalAddress()), TestContext.Current.CancellationToken);
        clientChannel = await ccf;
        Assert.True(ccf.IsCompletedSuccessfully);

        serverLatch.Wait(TestContext.Current.CancellationToken);
    }

    private sealed class RenegotiationServerInitializer : ChannelInitializer<ISocketChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;

        internal RenegotiationServerInitializer(SSLEngineTest test, SSLEngineTestParam param)
        {
            this.test = test;
            this.param = param;
        }

        protected override void InitChannel(ISocketChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));

            IChannelPipeline p = ch.Pipeline();

            SslHandler handler = test.serverSslCtx.NewHandler(ch.Alloc());

            p.AddLast(handler);
            p.AddLast(new RenegotiationServerHandler(test));
            test.serverConnectedChannel = ch;
        }
    }

    private sealed class RenegotiationServerHandler : ChannelInboundHandlerAdapter
    {
        private readonly SSLEngineTest test;

        internal RenegotiationServerHandler(SSLEngineTest test)
        {
            this.test = test;
        }

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent &&
                    ((SslHandshakeCompletionEvent) evt).IsSuccess())
            {
                // This data will be sent to the client before any of the re-negotiation data can be
                // sent. The client will read this, detect that it is not the response to
                // renegotiation which was expected, and respond with a fatal alert.
                _ = ctx.WriteAndFlushAsync(ctx.Alloc().Buffer(1).WriteByte(100));
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
            // The server then attempts to trigger a flush operation once the application data is
            // received from the client. The flush will encrypt all data and should not result in
            // deadlock.
            _ = ctx.Channel().EventLoop().ScheduleAsync(() =>
            {
                _ = ctx.WriteAndFlushAsync(ctx.Alloc().Buffer(1).WriteByte(101));
            }, TimeSpan.FromMilliseconds(500));
        }

        public override void ChannelInactive(IChannelHandlerContext ctx)
        {
            CountDown(test.serverLatch);
        }
    }

    private sealed class RenegotiationClientInitializer : ChannelInitializer<ISocketChannel>
    {
        private readonly SSLEngineTest test;
        private readonly SSLEngineTestParam param;

        internal RenegotiationClientInitializer(SSLEngineTest test, SSLEngineTestParam param)
        {
            this.test = test;
            this.param = param;
        }

        protected override void InitChannel(ISocketChannel ch)
        {
            ch.Config().SetAllocator(new TestByteBufAllocator(ch.Config().GetAllocator(), param.Type()));

            IChannelPipeline p = ch.Pipeline();

            SslHandler sslHandler = test.clientSslCtx.NewHandler(ch.Alloc());

            // The renegotiate is not expected to succeed, so we should stop trying in a timely manner so
            // the unit test can terminate relativley quicly.
            sslHandler.SetHandshakeTimeout(TimeSpan.FromSeconds(1));
            p.AddLast(sslHandler);
            p.AddLast(new RenegotiationClientHandler());
            p.AddLast(new SilenceExceptionHandler()
                    .MessageContains("no_renegotiation"));
        }
    }

    private sealed class RenegotiationClientHandler : ChannelInboundHandlerAdapter
    {
        private int handshakeCount;

        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            // OpenSSL SSLEngine sends a fatal alert for the renegotiation handshake because the
            // user data read as part of the handshake. The client receives this fatal alert and is
            // expected to shutdown the connection. The "invalid data" during the renegotiation
            // handshake is also delivered to channelRead(..) on the server.
            // JDK SSLEngine completes the renegotiation handshake and delivers the "invalid data"
            // is also delivered to channelRead(..) on the server. JDK SSLEngine does not send a
            // fatal error and so for testing purposes we close the connection after we have
            // completed the first renegotiation handshake (which is the second handshake).
            if (evt is SslHandshakeCompletionEvent && ++handshakeCount == 2)
            {
                _ = ctx.CloseAsync();
                return;
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ReferenceCountUtil.Release(msg);
            // Simulate a request that the server's application logic will think is invalid.
            _ = ctx.WriteAndFlushAsync(ctx.Alloc().Buffer(1).WriteByte(102));
            _ = ctx.Pipeline().Get<SslHandler>().RenegotiateAsync();
        }
    }

    [Fact]
    public void TestInvalidCipher()
    {
        X509Bundle cert = GetCachedCertificate();
        List<string> cipherList = new List<string>();
        cipherList.AddRange(SslUtils.DEFAULT_CIPHER_SUITES);
        cipherList.Add("InvalidCipher");
        SslHandler server = null;

        try
        {
            // CLR: newEngine(alloc) is NewHandler(alloc) (the SslHandler owns the SslStream options); the context
            // rejects the unknown name there with ArgumentException ("Unsupported CipherSuite: InvalidCipher"),
            // before the CipherSuitesPolicy that Windows lacks would be created (JdkSslContext.SetCipherSuitesPolicy).
            serverSslCtx = WrapContext(null, SslContextBuilder.ForServer(
                            (AsymmetricAlgorithm) cert.GetKeyPair(), cert.GetCertificate())
                    .SslProvider(SslServerProvider())
                    .Ciphers(cipherList).Build());
            server = serverSslCtx.NewHandler(UnpooledByteBufAllocator.Default);
            Assert.Fail();
        }
        catch (Exception expected) when (expected is ArgumentException || expected is AuthenticationException)
        {
            // expected when invalid cipher is used.
        }
        finally
        {
            // CLR: cleanupServerSslEngine releases the engine; the SslStream of a handler that never joined a pipeline
            // is disposed through the internal Engine(), as SniHandler/OptionalSslHandler do.
            server?.Engine().Dispose();
        }
    }

    // IMPORTANT: If this test fails, try rerunning the 'generate-certificate.sh' script.
    [Theory]
    [MemberData(nameof(NewTestParams))]
    public async Task TestRSASSAPSS(SSLEngineTestParam param)
    {
        char[] password = "password".ToCharArray();

        byte[] serverKeyStore = LoadKeyStore("rsaValidations-server-keystore.p12");

        byte[] clientKeyStore = LoadKeyStore("rsaValidation-user-certs.p12");

        SslStreamCertificateContext serverKeyManagerFactory = NewKeyManagerFactory(serverKeyStore, password, SslServerProvider());
        SslStreamCertificateContext clientKeyManagerFactory = NewKeyManagerFactory(clientKeyStore, password, SslClientProvider());

        FileInfo commonChain = ResourcesUtil.GetFile(GetType(), "rsapss-ca-cert.cert");
        ClientAuth auth = ClientAuth.REQUIRE;

        // SecTrust cannot build the path for the RSA-PSS client certificate. Validate it with PKIX.
        var validator = OperatingSystem.IsMacOS() ? PssClientTrustManager.Create(commonChain) : null;
        await MySetupMutualAuth(param, serverKeyManagerFactory, commonChain, clientKeyManagerFactory, commonChain,
                auth, false, true, validator);

        Assert.True(clientLatch.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        RethrowIfNotNull(clientException);
        Assert.True(serverLatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        RethrowIfNotNull(serverException);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestProtocolMatch(SSLEngineTestParam param)
    {
        TestProtocol(param, false, new[] { SslProtocols.TLS_v1_2 },
                new[] { "TLSv1", "TLSv1.1", SslProtocols.TLS_v1_2 });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestProtocolNoMatch(SSLEngineTestParam param)
    {
        TestProtocol(param, true, new[] { SslProtocols.TLS_v1_2 }, new[] { "TLSv1", "TLSv1.1" });
    }

    private void TestProtocol(SSLEngineTestParam param, bool handshakeFails,
            string[] clientProtocols, string[] serverProtocols)
    {
        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(certificate.GetCertificate())
                .SslProvider(SslClientProvider())
                .Protocols(clientProtocols)
                .EndpointIdentificationAlgorithm(null)
                .Build());
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Protocols(serverProtocols)
                        .Build());

        TestProtocolHandshake(param, clientContext, serverContext, handshakeFails);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestMultipleRecordsInOneBufferWithNonZeroPosition(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            byte[] firstPlaintext = new byte[1024];
            byte[] secondPlaintext = new byte[1024];
            secondPlaintext[0] = 1;

            byte[] firstRecord = WrapTlsRecord(client, firstPlaintext);
            byte[] secondRecord = WrapTlsRecord(client, secondPlaintext);
            const int positionOffset = 1;
            ByteBuf combined = server.Alloc().Buffer(positionOffset + firstRecord.Length + positionOffset);

            try
            {
                combined.WriteByte(0);
                combined.WriteBytes(firstRecord);
                // The buffer holds the first record and the first byte of the second.
                combined.WriteByte(secondRecord[0]);
                combined.SkipBytes(positionOffset);

                Assert.True(server.WriteInbound(combined.Retain()));
                Assert.Equal(positionOffset + firstRecord.Length, combined.ReaderIndex());
                Assert.Equal(positionOffset, combined.ReadableBytes());
                AssertTlsPlaintext(server, firstPlaintext);
                Assert.Empty(server.InboundMessages());

                Assert.True(server.WriteInbound(Unpooled.WrappedBuffer(secondRecord, positionOffset,
                        secondRecord.Length - positionOffset)));
                AssertTlsPlaintext(server, secondPlaintext);
                Assert.Empty(server.InboundMessages());
            }
            finally
            {
                combined.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestMultipleRecordsInOneBufferBiggerThenPacketBufferSize(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            // A TLS 1.2 record can carry 16 KiB plus 2048 bytes of expansion and its header.
            const int maxPacketSize = 16 * 1024 + 2048 + SslUtils.SSL_RECORD_HEADER_LENGTH;
            const int plaintextSize = 4096;
            ByteBuf encrypted = server.Alloc().Buffer(maxPacketSize * 2, maxPacketSize * 2);

            try
            {
                List<byte[]> plaintexts = new List<byte[]>();
                List<int> expectedPositions = new List<int>();

                do
                {
                    byte[] plaintext = new byte[plaintextSize];
                    plaintext[0] = (byte) (plaintexts.Count + 1);
                    encrypted.WriteBytes(WrapTlsRecord(client, plaintext));
                    plaintexts.Add(plaintext);
                    expectedPositions.Add(encrypted.WriterIndex());
                } while (encrypted.WriterIndex() <= maxPacketSize);

                Assert.True(plaintexts.Count >= 2);

                List<int> readPositions = new List<int>();
                server.Pipeline().AddLast(new TlsRecordReadObserver(encrypted, readPositions));

                Assert.True(server.WriteInbound(encrypted.Retain()));
                Assert.Equal(expectedPositions, readPositions);
                Assert.True(readPositions[0] < encrypted.WriterIndex());
                Assert.Equal(encrypted.WriterIndex(), encrypted.ReaderIndex());

                foreach (byte[] plaintext in plaintexts)
                {
                    AssertTlsPlaintext(server, plaintext);
                }

                Assert.Empty(server.InboundMessages());
            }
            finally
            {
                encrypted.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestBufferUnderFlow(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            byte[] plaintext = new byte[1024];
            byte[] record = WrapTlsRecord(client, plaintext);
            int headerLength = SslUtils.SSL_RECORD_HEADER_LENGTH;
            int lastByte = record.Length - 1;
            ByteBuf encrypted = server.Alloc().Buffer(record.Length, record.Length);

            try
            {
                encrypted.WriteBytes(record.AsSpan(0, headerLength - 1));
                Assert.False(server.WriteInbound(encrypted.Retain()));
                Assert.Equal(0, encrypted.ReaderIndex());

                Assert.False(server.WriteInbound(Unpooled.WrappedBuffer(record, headerLength - 1, 1)));
                Assert.Equal(headerLength, encrypted.WriterIndex());
                Assert.Equal(0, encrypted.ReaderIndex());

                Assert.False(server.WriteInbound(Unpooled.WrappedBuffer(record, headerLength, lastByte - headerLength)));
                Assert.Equal(lastByte, encrypted.WriterIndex());
                Assert.Equal(0, encrypted.ReaderIndex());

                Assert.True(server.WriteInbound(Unpooled.WrappedBuffer(record, lastByte, 1)));
                Assert.Equal(record.Length, encrypted.ReaderIndex());
                AssertTlsPlaintext(server, plaintext);
                Assert.Empty(server.InboundMessages());
            }
            finally
            {
                encrypted.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestPacketBufferSizeLimit(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            const int maxPlaintextSize = 16 * 1024;
            const int headerLength = SslUtils.SSL_RECORD_HEADER_LENGTH;
            const int maxPacketSize = headerLength + maxPlaintextSize + 2048;
            byte[] plaintext = new byte[maxPlaintextSize * 2];
            ByteBuf encrypted = server.Alloc().Buffer();
            ByteBuf received = client.Alloc().Buffer(plaintext.Length, plaintext.Length);

            try
            {
                Assert.True(server.WriteOutbound(Unpooled.WrappedBuffer(plaintext)));

                while (server.ReadOutbound<ByteBuf>() is ByteBuf output)
                {
                    try
                    {
                        encrypted.WriteBytes(output);
                    }
                    finally
                    {
                        output.Release();
                    }
                }

                int recordCount = 0;

                while (encrypted.IsReadable())
                {
                    int packetLength = SslUtils.GetEncryptedPacketLength(encrypted, encrypted.ReaderIndex(), false);
                    Assert.InRange(packetLength, headerLength + 1, maxPacketSize);
                    Assert.True(packetLength <= encrypted.ReadableBytes());
                    Assert.True(client.WriteInbound(encrypted.ReadRetainedSlice(packetLength)));
                    int plaintextStart = received.WriterIndex();

                    while (client.ReadInbound<ByteBuf>() is ByteBuf input)
                    {
                        try
                        {
                            received.WriteBytes(input);
                        }
                        finally
                        {
                            input.Release();
                        }
                    }

                    Assert.InRange(received.WriterIndex() - plaintextStart, 1, maxPlaintextSize);
                    recordCount++;
                }

                Assert.True(recordCount > 1);
                Assert.Equal(plaintext, ByteBufUtil.GetBytes(received));
            }
            finally
            {
                encrypted.Release();
                received.Release();
            }
        });
    }

    private void WithEmbeddedTlsPeers(SSLEngineTestParam param, Action<EmbeddedChannel, EmbeddedChannel> verify)
    {
        X509Bundle certificate = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(certificate.GetCertificate())
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .EndpointIdentificationAlgorithm(null)
                .Build());
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Protocols(param.Protocols())
                        .Ciphers(ciphers)
                        .Build());

        WithEmbeddedTlsPeers(param, clientContext, serverContext, verify);
    }

    private static void WithEmbeddedTlsPeers(SSLEngineTestParam param, SslContext clientContext, SslContext serverContext,
            Action<EmbeddedChannel, EmbeddedChannel> verify)
    {
        EmbeddedChannel client = new EmbeddedChannel();
        EmbeddedChannel server = new EmbeddedChannel();

        try
        {
            client.Config().SetAllocator(new TestByteBufAllocator(client.Alloc(), param.Type()));
            server.Config().SetAllocator(new TestByteBufAllocator(server.Alloc(), param.Type()));
            SslHandler clientHandler = clientContext.NewHandler(client.Alloc());
            SslHandler serverHandler = serverContext.NewHandler(server.Alloc());
            server.Pipeline().AddLast(serverHandler);
            client.Pipeline().AddLast(clientHandler);

            while (ParameterizedSslHandlerTest.ForwardTlsRecords(client, server) |
                    ParameterizedSslHandlerTest.ForwardTlsRecords(server, client))
            {
                // Drain the handshake records before writing application data.
            }

            Assert.True(clientHandler.HandshakeTask().IsCompletedSuccessfully, clientHandler.HandshakeTask().Exception?.ToString());
            Assert.True(serverHandler.HandshakeTask().IsCompletedSuccessfully, serverHandler.HandshakeTask().Exception?.ToString());

            verify(client, server);
        }
        finally
        {
            client.FinishAndReleaseAll();
            server.FinishAndReleaseAll();
        }
    }

    private static byte[] WrapTlsRecord(EmbeddedChannel client, byte[] plaintext)
    {
        Assert.True(client.WriteOutbound(Unpooled.WrappedBuffer(plaintext)));
        ByteBuf record = client.ReadOutbound<ByteBuf>();
        Assert.NotNull(record);

        try
        {
            Assert.True(record.IsReadable());
            Assert.Empty(client.OutboundMessages());

            return ByteBufUtil.GetBytes(record);
        }
        finally
        {
            record.Release();
        }
    }

    private static void AssertTlsPlaintext(EmbeddedChannel server, byte[] expected)
    {
        ByteBuf plaintext = server.ReadInbound<ByteBuf>();
        Assert.NotNull(plaintext);

        try
        {
            Assert.Equal(expected, ByteBufUtil.GetBytes(plaintext));
        }
        finally
        {
            plaintext.Release();
        }
    }

    private sealed class TlsRecordReadObserver : ChannelInboundHandlerAdapter
    {
        private readonly ByteBuf _encrypted;
        private readonly List<int> _readPositions;

        internal TlsRecordReadObserver(ByteBuf encrypted, List<int> readPositions)
        {
            _encrypted = encrypted;
            _readPositions = readPositions;
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object message)
        {
            _readPositions.Add(_encrypted.ReaderIndex());
            ctx.FireChannelRead(message);
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapBuffersNoWritePendingError(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            const int length = 1024 * 10;
            ByteBuf src = client.Alloc().Buffer(length, length);
            ByteBuf dst = client.Alloc().Buffer(1, 1);

            try
            {
                byte[] data = new byte[src.Capacity()];
                Random.Shared.NextBytes(data);
                src.WriteBytes(data);

                // Try to wrap multiple times so we are more likely to hit the issue.
                for (int i = 0; i < 100; i++)
                {
                    src.ReaderIndex(0);
                    dst.WriterIndex(0);
                    Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, clientEngine.EngineWrap(src, dst).GetStatus());
                }
            }
            finally
            {
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestAlertNotLostWhenHandshakeFailsAfterTask(SSLEngineTestParam param)
    {
        TestAlertNotLostWhenHandshakeFailsAfterTask0(param, false);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestAlertNotLostWhenHandshakeFailsAfterTaskEmptyDst(SSLEngineTestParam param)
    {
        TestAlertNotLostWhenHandshakeFailsAfterTask0(param, true);
    }

    private void TestAlertNotLostWhenHandshakeFailsAfterTask0(SSLEngineTestParam param, bool emptyDstFirst)
    {
        Assert.SkipUnless(param.Combo().protocol == SslProtocols.TLS_v1_3, "Requires TLS 1.3.");

        X509Bundle ssc = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        var client = new InvalidSignatureTlsClient(ssc.GetCertificate(),
                (int) Enum.Parse<TlsCipherSuite>(param.Combo().cipher));
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(
                        (AsymmetricAlgorithm) ssc.GetKeyPair(), ssc.GetCertificate())
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .ClientAuth(ClientAuth.REQUIRE)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());

        var alloc = new TestByteBufAllocator(UnpooledByteBufAllocator.Default, param.Type());
        SslHandler server = serverSslCtx.NewHandler(alloc);
        ByteBuf cToS = alloc.Buffer(SslHandler.PACKET_BUFFER_SIZE);
        ByteBuf sToC = alloc.Buffer(SslHandler.PACKET_BUFFER_SIZE);
        ByteBuf serverAppBuffer = alloc.Buffer(SslHandler.MAX_PLAINTEXT_LENGTH);
        ByteBuf empty = Unpooled.EmptyBuffer;

        try
        {
            bool clientFinished = false;
            for (int i = 0; i < 16 && !clientFinished; i++)
            {
                clientFinished |= client.WrapAll(cToS.Clear());
                UnwrapAll(server, cToS, serverAppBuffer);
                if (clientFinished)
                {
                    break;
                }

                WrapAll(server, empty, sToC.Clear());
                client.UnwrapAll(sToC);
            }

            Assert.True(clientFinished);
            Assert.True(client.Signed);

            if (emptyDstFirst)
            {
                // An empty destination must signal overflow so the caller knows to provide more space for the alert.
                SslHandler.EngineResult emptyResult = server.EngineWrap(empty, empty);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, emptyResult.GetStatus());
                Assert.Equal(SslHandler.HandshakeStatus.NEED_WRAP, emptyResult.GetHandshakeStatus());
                Assert.Equal(0, emptyResult.BytesConsumed());
                Assert.Equal(0, emptyResult.BytesProduced());
            }

            Assert.Equal(SslHandler.HandshakeStatus.NEED_WRAP, server.EngineGetHandshakeStatus());
            SslHandler.EngineResult result = server.EngineWrap(empty, sToC.Clear());
            Assert.Equal(SslHandler.HandshakeStatus.NEED_WRAP, result.GetHandshakeStatus());
            Assert.True(result.BytesProduced() > 0);
            Assert.Equal(result.BytesProduced(), sToC.WriterIndex());
            Assert.Throws<AuthenticationException>(() => server.EngineWrap(empty, sToC));

            // The client must receive the alert.
            Assert.Throws<TlsFatalAlertReceived>(() => client.UnwrapAll(sToC));
        }
        finally
        {
            server.EngineDispose();
            cToS.Release();
            sToC.Release();
            serverAppBuffer.Release();
        }
    }

    private static bool WrapAll(SslHandler engine, ByteBuf src, ByteBuf dst)
    {
        bool finished = false;
        for (;;)
        {
            SslHandler.EngineResult result = engine.EngineWrap(src, dst);
            if (result.GetHandshakeStatus() == SslHandler.HandshakeStatus.FINISHED)
            {
                finished = true;
            }

            if (result.BytesProduced() == 0)
            {
                return finished;
            }
        }
    }

    private static void UnwrapAll(SslHandler engine, ByteBuf input, ByteBuf output)
    {
        while (input.IsReadable())
        {
            int length = SslUtils.SSL_RECORD_HEADER_LENGTH + input.GetUnsignedShort(input.ReaderIndex() + 3);
            SslHandler.EngineResult result = engine.EngineUnwrap(input, length, output);
            if (result.BytesConsumed() == 0)
            {
                break;
            }

            input.SkipBytes(result.BytesConsumed());
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestOnlySmallBufferNeededForWrap(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            const int srcLen = 1024;
            ByteBuf src = client.Alloc().Buffer(srcLen, srcLen).WriteZero(srcLen);
            int capacity = src.Capacity() + clientEngine.MaxWrapOverhead();
            ByteBuf dstTooSmall = client.Alloc().Buffer(capacity - 1, capacity - 1);
            ByteBuf dst = client.Alloc().Buffer(capacity, capacity);

            try
            {
                SslHandler.EngineResult result = clientEngine.EngineWrap(src, dstTooSmall);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                Assert.Equal(src.Capacity(), src.ReadableBytes());
                Assert.Equal(dst.Capacity(), dst.WritableBytes());

                result = clientEngine.EngineWrap(src, dst);
                src.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(srcLen, result.BytesConsumed());
                Assert.Equal(0, src.ReadableBytes());
                Assert.True(result.BytesProduced() > srcLen);
                Assert.Equal(src.Capacity() - result.BytesConsumed(), src.ReadableBytes());
                Assert.Equal(dst.Capacity() - result.BytesProduced(), dst.WritableBytes());
            }
            finally
            {
                src.Release();
                dstTooSmall.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestNeededDstCapacityIsCorrectlyCalculated(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            ByteBuf src = client.Alloc().Buffer(1024, 1024).WriteZero(1024);
            ByteBuf src2 = src.Duplicate();
            ByteBuf[] srcs = { src, src2 };
            int capacity = src.Capacity() + clientEngine.MaxWrapOverhead();
            ByteBuf dst = client.Alloc().Buffer(capacity, capacity);

            try
            {
                SslHandler.EngineResult result = clientEngine.EngineWrap(srcs, dst);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, src.ReaderIndex());
                Assert.Equal(0, src2.ReaderIndex());
                Assert.Equal(0, dst.WriterIndex());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
            }
            finally
            {
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestSrcsLenOverFlowCorrectlyHandled(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            ByteBuf src = client.Alloc().Buffer(1024, 1024).WriteZero(1024);
            int capacity = clientEngine.MaxEncryptedPacketLength() - 1;
            ByteBuf dst = client.Alloc().Buffer(capacity, capacity);

            try
            {
                long srcsLen = 0;
                const long maxLen = (long) int.MaxValue * 2;
                ByteBuf[] srcs = new ByteBuf[(maxLen + src.Capacity() - 1) / src.Capacity()];
                int index = 0;

                while (srcsLen < maxLen)
                {
                    ByteBuf dup = src.Duplicate();
                    srcs[index++] = dup;
                    srcsLen += dup.Capacity();
                }

                SslHandler.EngineResult result = clientEngine.EngineWrap(srcs, dst);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());

                foreach (ByteBuf buffer in srcs)
                {
                    Assert.Equal(0, buffer.ReaderIndex());
                }

                Assert.Equal(0, dst.WriterIndex());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
            }
            finally
            {
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public void TestCalculateOutNetBufSizeOverflow(SSLEngineTestParam param)
    {
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());

        SslHandler clientEngine = clientSslCtx.NewHandler(UnpooledByteBufAllocator.Default);
        try
        {
            int value = clientEngine.CalculateOutNetBufSize(int.MaxValue, 1);
            Assert.True(value > 0);
        }
        finally
        {
            clientEngine.EngineDispose();
        }
    }

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public void TestCalculateOutNetBufSize0(SSLEngineTestParam param)
    {
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());

        SslHandler clientEngine = clientSslCtx.NewHandler(UnpooledByteBufAllocator.Default);
        try
        {
            Assert.True(clientEngine.CalculateOutNetBufSize(0, 1) > 0);
        }
        finally
        {
            clientEngine.EngineDispose();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestCorrectlyCalculateSpaceForAlert(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            clientEngine.EngineCloseOutbound();

            ByteBuf empty = Unpooled.EmptyBuffer;
            ByteBuf dst = client.Alloc().Buffer(SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
            try
            {
                // Limit the destination to one byte, then retry with the full packet buffer.
                SslHandler.EngineResult result = clientEngine.EngineWrap(empty, dst.Slice(0, 1).Clear());
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());

                result = clientEngine.EngineWrap(empty, dst);
                Assert.Equal(SslHandler.Status.CLOSED, result.GetStatus());

                int length = SslUtils.GetEncryptedPacketLength(new[] { dst.ReadableMemory }, 0);
                Assert.Equal(length, dst.ReadableBytes());
            }
            finally
            {
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapAfterCloseOutbound(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            ByteBuf dst = client.Alloc().Buffer(SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
            ByteBuf src = client.Alloc().Buffer(1024, 1024).WriteZero(1024);

            try
            {
                // This will produce a close_notify.
                clientEngine.EngineCloseOutbound();
                SslHandler.EngineResult result = clientEngine.EngineWrap(src, dst);
                Assert.Equal(SslHandler.Status.CLOSED, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.True(result.BytesProduced() > 0);

                Assert.True(clientEngine.EngineIsOutboundDone());
                Assert.False(clientEngine.EngineIsInboundDone());
            }
            finally
            {
                src.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapWithDifferentSizesTLSv1(SSLEngineTestParam param)
    {
        TestWrapWithDifferentSizes(param, "TLSv1",
                "AES128-SHA", "ECDHE-RSA-AES128-SHA", "DES-CBC3-SHA",
                "AECDH-DES-CBC3-SHA", "CAMELLIA128-SHA", "SEED-SHA",
                "RC4-MD5", "AES256-SHA", "ADH-DES-CBC3-SHA",
                "EDH-RSA-DES-CBC3-SHA", "ADH-RC4-MD5", "IDEA-CBC-SHA",
                "RC4-SHA", "CAMELLIA256-SHA", "AECDH-RC4-SHA",
                "ECDHE-RSA-DES-CBC3-SHA", "ECDHE-RSA-AES256-SHA", "ECDHE-RSA-RC4-SHA");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapWithDifferentSizesTLSv1_1(SSLEngineTestParam param)
    {
        TestWrapWithDifferentSizes(param, "TLSv1.1",
                "ECDHE-RSA-AES256-SHA", "AES256-SHA", "CAMELLIA256-SHA",
                "ECDHE-RSA-AES256-SHA", "SEED-SHA", "CAMELLIA128-SHA",
                "IDEA-CBC-SHA", "AECDH-RC4-SHA", "ADH-RC4-MD5",
                "RC4-SHA", "ECDHE-RSA-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA",
                "AECDH-DES-CBC3-SHA", "ADH-DES-CBC3-SHA", "DES-CBC3-SHA");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapWithDifferentSizesTLSv1_2(SSLEngineTestParam param)
    {
        TestWrapWithDifferentSizes(param, SslProtocols.TLS_v1_2,
                "AES128-SHA", "ECDHE-RSA-AES128-SHA", "DES-CBC3-SHA",
                "AES128-GCM-SHA256", "ECDHE-RSA-AES256-SHA384", "AECDH-DES-CBC3-SHA",
                "AES256-GCM-SHA384", "AES256-SHA256", "ECDHE-RSA-AES128-GCM-SHA256",
                "ECDHE-RSA-AES128-SHA256", "CAMELLIA128-SHA", "SEED-SHA",
                "RC4-MD5", "AES256-SHA", "ADH-DES-CBC3-SHA",
                "EDH-RSA-DES-CBC3-SHA", "ADH-RC4-MD5", "RC4-SHA",
                "CAMELLIA256-SHA", "AES128-SHA256", "AECDH-RC4-SHA",
                "ECDHE-RSA-DES-CBC3-SHA", "ECDHE-RSA-AES256-GCM-SHA384", "ECDHE-RSA-AES256-SHA",
                "ECDHE-RSA-RC4-SHA");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestWrapWithDifferentSizesSSLv3(SSLEngineTestParam param)
    {
        TestWrapWithDifferentSizes(param, "SSLv3",
                "ADH-AES128-SHA", "ADH-CAMELLIA128-SHA", "AECDH-AES128-SHA",
                "AECDH-DES-CBC3-SHA", "CAMELLIA128-SHA", "DHE-RSA-AES256-SHA",
                "SEED-SHA", "RC4-MD5", "ADH-AES256-SHA",
                "ADH-SEED-SHA", "ADH-DES-CBC3-SHA", "EDH-RSA-DES-CBC3-SHA",
                "ADH-RC4-MD5", "IDEA-CBC-SHA", "DHE-RSA-AES128-SHA",
                "RC4-SHA", "CAMELLIA256-SHA", "AECDH-RC4-SHA",
                "DHE-RSA-SEED-SHA", "AECDH-AES256-SHA", "ECDHE-RSA-DES-CBC3-SHA",
                "ADH-CAMELLIA256-SHA", "DHE-RSA-CAMELLIA256-SHA", "DHE-RSA-CAMELLIA128-SHA",
                "ECDHE-RSA-RC4-SHA");
    }

    private void TestWrapWithDifferentSizes(SSLEngineTestParam param, string protocol, params string[] ciphers)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsAndroid())
        {
            Assert.Skip("CipherSuitesPolicy is not supported on this platform.");
            return;
        }

#pragma warning disable SYSLIB0039, CS0618
        AuthSslProtocols enabled = protocol switch
        {
            "SSLv3" => AuthSslProtocols.Ssl3,
            "TLSv1" => AuthSslProtocols.Tls,
            "TLSv1.1" => AuthSslProtocols.Tls11,
            SslProtocols.TLS_v1_2 => AuthSslProtocols.Tls12,
            _ => throw new ArgumentException(nameof(protocol))
        };
#pragma warning restore SYSLIB0039, CS0618

        try
        {
            Assert.SkipUnless(SslUtils.ProbeNegotiatedProtocol(enabled) == enabled, protocol + " not supported");
        }
        catch (AuthenticationException e) when (IsUnsupportedProtocol(e))
        {
            Assert.Skip(protocol + " not supported: " + e.GetBaseException().Message);
        }

        bool tested = false;
        foreach (string cipher in ciphers)
        {
            string name = CipherSuiteConverter.ToJava(cipher, "TLS");
            if (!Enum.TryParse(name, out TlsCipherSuite suite) ||
                !new CipherSuitesPolicy(new[] { suite }).AllowedCipherSuites.Contains(suite))
            {
                continue;
            }

            // Secure Transport accepts identifiers in a policy that it cannot negotiate.
            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    var policy = new CipherSuitesPolicy(new[] { suite });
                    if (SslUtils.ProbeNegotiatedProtocol(enabled, policy) != enabled)
                    {
                        continue;
                    }
                }
                catch (AuthenticationException e) when (IsUnsupportedAppleCipher(e.GetBaseException()))
                {
                    continue;
                }
            }

            // SslStream takes the protocol and cipher policy when creating each pair of handlers.
            X509Bundle ssc = GetCachedCertificate();
            SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                    .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                    .SslProvider(SslClientProvider())
                    .Protocols(protocol)
                    .Ciphers(new[] { name })
                    .Build());
            SslContext serverContext = WrapContext(param, SslContextBuilder.ForServer(
                            (AsymmetricAlgorithm) ssc.GetKeyPair(), ssc.GetCertificate())
                    .SslProvider(SslServerProvider())
                    .Protocols(protocol)
                    .Ciphers(new[] { name })
                    .Build());

            try
            {
                WithEmbeddedTlsPeers(param, clientContext, serverContext, (client, server) =>
                {
                    SslHandler engine = client.Pipeline().Get<SslHandler>();
                    Assert.Equal(enabled, engine.Engine().SslProtocol);
                    Assert.Equal(suite, engine.Engine().NegotiatedCipherSuite);

                    int srcLen = 64;
                    do
                    {
                        TestWrapDstBigEnough(client.Alloc(), engine, srcLen);
                        srcLen += 64;
                    } while (srcLen < SslHandler.MAX_PLAINTEXT_LENGTH);

                    TestWrapDstBigEnough(client.Alloc(), engine, SslHandler.MAX_PLAINTEXT_LENGTH);
                });
            }
            catch (Exception e) when (IsUnsupportedProtocol(e))
            {
                Assert.Skip(protocol + " not supported with cipher " + cipher);
            }

            tested = true;
        }

        Assert.SkipUnless(tested, "No supported cipher for " + protocol);
    }

    private static bool IsUnsupportedAppleCipher(Exception cause)
    {
        // SSLSetEnabledCiphers returns errSecParam for a single unsupported suite.
        return cause.GetType().FullName == "Interop+AppleCrypto+SslException" &&
                (cause.HResult == -50 || cause.Message is "One or more parameters passed to a function were not valid."
                        or "bad protocol version" or "Cipher Suite negotiation failure");
    }

    private static bool IsUnsupportedProtocol(Exception e)
    {
        string message = e.GetBaseException().Message;
        return message.Contains("unsupported protocol", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("no protocols available", StringComparison.OrdinalIgnoreCase);
    }

    private static void TestWrapDstBigEnough(IByteBufAllocator alloc, SslHandler engine, int srcLen)
    {
        ByteBuf src = alloc.Buffer(srcLen, srcLen).WriteZero(srcLen);
        int capacity = srcLen + engine.MaxWrapOverhead();
        ByteBuf dst = alloc.Buffer(capacity, capacity);

        try
        {
            SslHandler.EngineResult result = engine.EngineWrap(src, dst);
            Assert.Equal(SslHandler.Status.OK, result.GetStatus());
            int consumed = result.BytesConsumed();
            int produced = result.BytesProduced();
            src.SkipBytes(consumed);
            Assert.Equal(srcLen, consumed);
            Assert.True(produced > consumed);

            Assert.Equal(produced, dst.ReadableBytes());
            Assert.False(src.IsReadable());
        }
        finally
        {
            src.Release();
            dst.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestMultipleRecordsInOneBufferWithNonZeroPositionJDKCompatabilityModeOff(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            const int plainClientOutLen = 1024;
            ByteBuf plainClientOut = client.Alloc().Buffer(plainClientOutLen, plainClientOutLen)
                    .WriteZero(plainClientOutLen);
            ByteBuf plainServerOut = server.Alloc().Buffer(
                    SslHandler.MAX_PLAINTEXT_LENGTH, SslHandler.MAX_PLAINTEXT_LENGTH);
            ByteBuf encClientToServer = client.Alloc().Buffer(
                    SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
            const int positionOffset = 1;
            int capacity = encClientToServer.Capacity() * 2 + positionOffset;
            ByteBuf combinedEncClientToServer = server.Alloc().Buffer(capacity, capacity);

            try
            {
                combinedEncClientToServer.WriterIndex(positionOffset);
                SslHandler.EngineResult result = clientEngine.EngineWrap(plainClientOut, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(plainClientOut.Capacity(), result.BytesConsumed());
                Assert.True(result.BytesProduced() > 0);

                combinedEncClientToServer.WriteBytes(encClientToServer);
                encClientToServer.Clear();

                result = clientEngine.EngineWrap(plainClientOut, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(plainClientOut.Capacity(), result.BytesConsumed());
                Assert.True(result.BytesProduced() > 0);

                combinedEncClientToServer.WriteBytes(encClientToServer);
                combinedEncClientToServer.ReaderIndex(positionOffset);
                // Leave the last byte of the second record outside the readable range.
                combinedEncClientToServer.WriterIndex(combinedEncClientToServer.WriterIndex() - positionOffset);
                int combinedEncClientToServerLen = combinedEncClientToServer.ReadableBytes();

                result = serverEngine.EngineUnwrap(combinedEncClientToServer, combinedEncClientToServerLen,
                        plainServerOut, jdkCompatibilityMode: false);
                combinedEncClientToServer.SkipBytes(result.BytesConsumed());
                Assert.Equal(0, combinedEncClientToServer.ReadableBytes());
                Assert.Equal(combinedEncClientToServerLen, result.BytesConsumed());
                Assert.Equal(plainClientOutLen, result.BytesProduced());
            }
            finally
            {
                plainClientOut.Release();
                plainServerOut.Release();
                encClientToServer.Release();
                combinedEncClientToServer.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestInputTooBigAndFillsUpBuffersJDKCompatabilityModeOff(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            const int appSize = SslHandler.MAX_PLAINTEXT_LENGTH;
            ByteBuf plainClient = client.Alloc().Buffer(appSize + 100, appSize + 100).WriteZero(appSize + 100);
            ByteBuf plainClient2 = client.Alloc().Buffer(512, 512).WriteZero(512);
            ByteBuf plainClientTotal = client.Alloc().Buffer(plainClient.Capacity() + plainClient2.Capacity());

            // The capacity is designed to trigger an overflow condition.
            ByteBuf encClientToServerTooSmall = client.Alloc().Buffer(appSize + 28, appSize + 28);
            ByteBuf encClientToServer = client.Alloc().Buffer(appSize, appSize);
            ByteBuf encClientToServerTotal = client.Alloc().Buffer(appSize << 1, appSize << 1);
            ByteBuf plainServer = server.Alloc().Buffer(appSize << 1, appSize << 1);

            try
            {
                plainClientTotal.WriteBytes(plainClient.Duplicate());
                plainClientTotal.WriteBytes(plainClient2.Duplicate());

                int plainClientRemaining = plainClient.ReadableBytes();
                int encClientToServerTooSmallRemaining = encClientToServerTooSmall.WritableBytes();
                SslHandler.EngineResult result = clientEngine.EngineWrap(plainClient, encClientToServerTooSmall,
                        jdkCompatibilityMode: false);
                plainClient.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClientRemaining - plainClient.ReadableBytes(), result.BytesConsumed());
                Assert.Equal(encClientToServerTooSmallRemaining - encClientToServerTooSmall.WritableBytes(),
                        result.BytesProduced());

                result = clientEngine.EngineWrap(plainClient, encClientToServerTooSmall,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());

                plainClientRemaining = plainClient.ReadableBytes();
                int encClientToServerRemaining = encClientToServer.WritableBytes();
                result = clientEngine.EngineWrap(plainClient, encClientToServer,
                        jdkCompatibilityMode: false);
                plainClient.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClientRemaining, result.BytesConsumed());
                Assert.Equal(encClientToServerRemaining - encClientToServer.WritableBytes(), result.BytesProduced());
                Assert.Equal(0, plainClient.ReadableBytes());

                int plainClient2Remaining = plainClient2.ReadableBytes();
                encClientToServerRemaining = encClientToServer.WritableBytes();
                result = clientEngine.EngineWrap(plainClient2, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClient2Remaining, result.BytesConsumed());
                Assert.Equal(encClientToServerRemaining - encClientToServer.WritableBytes(), result.BytesProduced());

                encClientToServerTotal.WriteBytes(encClientToServerTooSmall);
                encClientToServerTotal.WriteBytes(encClientToServer);

                // Unwrap in a single call.
                int encClientToServerTotalRemaining = encClientToServerTotal.ReadableBytes();
                result = serverEngine.EngineUnwrap(encClientToServerTotal, encClientToServerTotalRemaining,
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(encClientToServerTotalRemaining, result.BytesConsumed());
                Assert.Equal(plainClientTotal, plainServer);
            }
            finally
            {
                plainClient.Release();
                plainClient2.Release();
                plainClientTotal.Release();
                encClientToServerTooSmall.Release();
                encClientToServer.Release();
                encClientToServerTotal.Release();
                plainServer.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestPartialPacketUnwrapJDKCompatabilityModeOff(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            ByteBuf plainClient = client.Alloc().Buffer(1024, 1024).WriteZero(1024);
            ByteBuf plainClient2 = client.Alloc().Buffer(512, 512).WriteZero(512);
            ByteBuf plainClientTotal = client.Alloc().Buffer(plainClient.Capacity() + plainClient2.Capacity());
            ByteBuf encClientToServer = client.Alloc().Buffer(
                    SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
            ByteBuf plainServer = server.Alloc().Buffer(
                    SslHandler.MAX_PLAINTEXT_LENGTH, SslHandler.MAX_PLAINTEXT_LENGTH);

            try
            {
                plainClientTotal.WriteBytes(plainClient.Duplicate());
                plainClientTotal.WriteBytes(plainClient2.Duplicate());

                SslHandler.EngineResult result = clientEngine.EngineWrap(plainClient, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClient.Capacity(), result.BytesConsumed());
                int encClientLen = result.BytesProduced();

                result = clientEngine.EngineWrap(plainClient2, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClient2.Capacity(), result.BytesConsumed());

                // Consume a partial TLS packet.
                ByteBuf encClientFirstHalf = encClientToServer.Duplicate().WriterIndex(encClientLen / 2);
                result = serverEngine.EngineUnwrap(encClientFirstHalf, encClientFirstHalf.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(encClientLen / 2, result.BytesConsumed());
                encClientToServer.SkipBytes(result.BytesConsumed());

                // Decode the rest of the first record and all but the last byte of the second.
                ByteBuf encClientAllButLastByte = encClientToServer.Duplicate();
                int encClientAllButLastByteLen = encClientAllButLastByte.ReadableBytes() - 1;
                encClientAllButLastByte.WriterIndex(encClientAllButLastByte.WriterIndex() - 1);
                result = serverEngine.EngineUnwrap(encClientAllButLastByte, encClientAllButLastByteLen,
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(encClientAllButLastByteLen, result.BytesConsumed());
                encClientToServer.SkipBytes(result.BytesConsumed());

                // Read the last byte and verify the original content has been decrypted.
                result = serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(1, result.BytesConsumed());
                Assert.Equal(plainClientTotal, plainServer);
            }
            finally
            {
                plainClient.Release();
                plainClient2.Release();
                plainClientTotal.Release();
                encClientToServer.Release();
                plainServer.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestBufferUnderFlowAvoidedIfJDKCompatabilityModeOff(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            ByteBuf plainClient = client.Alloc().Buffer(1024, 1024).WriteZero(1024);
            ByteBuf encClientToServer = client.Alloc().Buffer(
                    SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
            int applicationBufferSize = serverEngine.GetApplicationBufferSize();
            ByteBuf plainServer = server.Alloc().Buffer(applicationBufferSize, applicationBufferSize);

            try
            {
                SslHandler.EngineResult result = clientEngine.EngineWrap(plainClient, encClientToServer,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(plainClient.Capacity(), result.BytesConsumed());

                int remaining = encClientToServer.ReadableBytes();
                const int headerLength = SslUtils.SSL_RECORD_HEADER_LENGTH;

                // A partial header is consumed even though it produces no plaintext.
                encClientToServer.WriterIndex(headerLength - 1);
                result = serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(headerLength - 1, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                encClientToServer.SkipBytes(result.BytesConsumed());
                remaining -= result.BytesConsumed();

                encClientToServer.WriterIndex(headerLength);
                result = serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(1, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                encClientToServer.SkipBytes(result.BytesConsumed());
                remaining -= result.BytesConsumed();

                encClientToServer.WriterIndex(remaining - 1);
                result = serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(encClientToServer.WriterIndex() - headerLength, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                encClientToServer.SkipBytes(result.BytesConsumed());
                remaining -= result.BytesConsumed();

                // ByteBuffer.limit(remaining) also clamps the current position to the new limit.
                encClientToServer.SetIndex(remaining, remaining);
                Assert.Equal(0, encClientToServer.ReadableBytes());
                result = serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                        plainServer, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.BUFFER_UNDERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());

                // Replaying the prefix instead of the tail corrupts the record. SslStream exposes no
                // queued alert here, so sslReadErrorResult's immediate failure path applies.
                encClientToServer.ReaderIndex(0);
                Assert.Equal(remaining, encClientToServer.ReadableBytes());
                AuthenticationException failure = Assert.Throws<AuthenticationException>(() =>
                        serverEngine.EngineUnwrap(encClientToServer, encClientToServer.ReadableBytes(),
                                plainServer, jdkCompatibilityMode: false));
                Assert.IsType<IOException>(failure.InnerException);
                Assert.Equal(0, plainServer.WriterIndex());
            }
            finally
            {
                plainClient.Release();
                encClientToServer.Release();
                plainServer.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapFullRecordIntoBufferSizedForThePlaintext(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            byte[] data = new byte[SslHandler.MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            ByteBuf enc = WrapFullRecord(client, data);
            int recordLength = enc.ReadableBytes();

            // Only the plaintext needs to fit, even though the cipher overhead makes the record longer.
            ByteBuf plain = server.Alloc().Buffer(data.Length, data.Length);
            try
            {
                SslHandler.EngineResult result = serverEngine.EngineUnwrap(enc, recordLength, plain);
                enc.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(recordLength, result.BytesConsumed());
                Assert.Equal(SslHandler.MAX_PLAINTEXT_LENGTH, result.BytesProduced());
                Assert.Equal(0, enc.ReadableBytes());
                Assert.Equal(SslHandler.MAX_PLAINTEXT_LENGTH, serverEngine.GetApplicationBufferSize());
                Assert.Equal(data, ByteBufUtil.GetBytes(plain));
            }
            finally
            {
                enc.Release();
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapFullRecordIntoTooSmallBufferReportsOverflow(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            byte[] data = new byte[SslHandler.MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            ByteBuf enc = WrapFullRecord(client, data);
            int recordLength = enc.ReadableBytes();
            ByteBuf tooSmall = server.Alloc().Buffer(data.Length - 1, data.Length - 1);
            ByteBuf plain = null;

            try
            {
                SslHandler.EngineResult result = serverEngine.EngineUnwrap(enc, recordLength, tooSmall);
                enc.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
                Assert.Equal(recordLength, enc.ReadableBytes());
                // The caller is told how much space the record may need.
                Assert.Equal(SslHandler.MAX_RECORD_SIZE, serverEngine.GetApplicationBufferSize());

                int capacity = serverEngine.GetApplicationBufferSize();
                plain = server.Alloc().Buffer(capacity, capacity);
                result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(recordLength, result.BytesConsumed());
                Assert.Equal(SslHandler.MAX_PLAINTEXT_LENGTH, result.BytesProduced());
                Assert.Equal(data, ByteBufUtil.GetBytes(plain));
            }
            finally
            {
                enc.Release();
                tooSmall.Release();
                plain?.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapRecordLongerThanMaxRecordSizeFails(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            const int length = SslHandler.MAX_RECORD_SIZE + 1;
            ByteBuf header = server.Alloc().Buffer(SslUtils.SSL_RECORD_HEADER_LENGTH, SslUtils.SSL_RECORD_HEADER_LENGTH);
            ByteBuf dst = server.Alloc().Buffer(SslHandler.MAX_PLAINTEXT_LENGTH, SslHandler.MAX_PLAINTEXT_LENGTH);

            try
            {
                // Only the header of an application data record that is longer than any valid record.
                header.WriteByte(SslUtils.SSL_CONTENT_TYPE_APPLICATION_DATA).WriteByte(3).WriteByte(3).WriteShort(length);
                AuthenticationException exception = Assert.Throws<AuthenticationException>(() =>
                        serverEngine.EngineUnwrap(header, header.ReadableBytes(), dst));
                Assert.Contains("Illegal packet length", exception.Message);
            }
            finally
            {
                header.Release();
                dst.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapHeapBufferIntoSmallerBufferCopiesEachRecordOnce(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            byte[] data = new byte[4 * SslHandler.MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            var enc = WrapIntoHeapBuffer(client, data, SslHandler.MAX_PLAINTEXT_LENGTH);
            ByteBuf plain = Unpooled.DirectBuffer(SslHandler.MAX_PLAINTEXT_LENGTH, SslHandler.MAX_PLAINTEXT_LENGTH);
            ByteBuf received = Unpooled.Buffer(data.Length, data.Length);

            try
            {
                // Every unwrap should only copy the record that fits.
                enc.CopiedBytes = 0;
                int calls = 0;
                while (enc.IsReadable())
                {
                    SslHandler.EngineResult result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain,
                            jdkCompatibilityMode: false);
                    enc.SkipBytes(result.BytesConsumed());
                    Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                    Assert.Equal(SslHandler.MAX_PLAINTEXT_LENGTH, result.BytesProduced());
                    received.WriteBytes(plain);
                    plain.Clear();
                    calls++;
                }

                Assert.Equal(data, ByteBufUtil.GetBytes(received));
                Assert.True(enc.CopiedBytes <= (long) calls * SslHandler.PACKET_BUFFER_SIZE);
            }
            finally
            {
                enc.Release();
                plain.Release();
                received.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapHeapBufferIntoBufferThatBufferedPlaintextFillsCopiesNothing(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            byte[] data = new byte[2 * SslHandler.MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            var enc = WrapIntoHeapBuffer(client, data, SslHandler.MAX_PLAINTEXT_LENGTH);
            ByteBuf received = Unpooled.Buffer(data.Length, data.Length);
            const int half = SslHandler.MAX_PLAINTEXT_LENGTH / 2;
            ByteBuf plain = Unpooled.DirectBuffer(half, half);
            ByteBuf full = null;

            try
            {
                int firstRecordLength = SslUtils.GetEncryptedPacketLength(new[] { enc.ReadableMemory }, 0);

                // Only half of the plaintext of the first record fits, the engine keeps the rest.
                SslHandler.EngineResult result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain,
                        jdkCompatibilityMode: false);
                enc.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(firstRecordLength, result.BytesConsumed());
                Assert.Equal(half, result.BytesProduced());
                received.WriteBytes(plain);

                // The rest fills the destination, so nothing of the second record needs to be copied.
                plain.Clear();
                enc.CopiedBytes = 0;
                result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(half, result.BytesProduced());
                Assert.Equal(0, enc.CopiedBytes);
                received.WriteBytes(plain);

                int secondRecordLength = enc.ReadableBytes();
                full = Unpooled.DirectBuffer(SslHandler.MAX_PLAINTEXT_LENGTH, SslHandler.MAX_PLAINTEXT_LENGTH);
                result = serverEngine.EngineUnwrap(enc, secondRecordLength, full, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(secondRecordLength, result.BytesConsumed());
                Assert.Equal(SslHandler.MAX_PLAINTEXT_LENGTH, result.BytesProduced());
                received.WriteBytes(full);
                Assert.Equal(data, ByteBufUtil.GetBytes(received));
            }
            finally
            {
                enc.Release();
                plain.Release();
                full?.Release();
                received.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapEmptySourceDrainsPendingPlaintext(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
            byte[] data = new byte[SslHandler.MAX_PLAINTEXT_LENGTH];
            int chunk = (data.Length - 200) / 2;
            Random.Shared.NextBytes(data);
            ByteBuf enc = WrapFullRecord(client, data);
            int recordLength = enc.ReadableBytes();
            ByteBuf received = Unpooled.Buffer(data.Length, data.Length);
            ByteBuf plain = server.Alloc().Buffer(chunk, chunk);
            ByteBuf empty = server.Alloc().Buffer(0, 0);

            try
            {
                // The record is consumed at once, but only a part of its plaintext fits.
                SslHandler.EngineResult result = serverEngine.EngineUnwrap(enc, recordLength, plain,
                        jdkCompatibilityMode: false);
                enc.SkipBytes(result.BytesConsumed());
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(recordLength, result.BytesConsumed());
                Assert.Equal(chunk, result.BytesProduced());
                Assert.False(enc.IsReadable());
                received.WriteBytes(plain);

                // A single empty source must still hand out the plaintext left inside the engine.
                plain.Clear();
                result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.BUFFER_OVERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(chunk, result.BytesProduced());
                received.WriteBytes(plain);

                // The same must hold when the empty source is one of multiple sources.
                plain.Clear();
                result = serverEngine.EngineUnwrap(new[] { empty, enc }, plain, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(data.Length - 2 * chunk, result.BytesProduced());
                received.WriteBytes(plain);
                Assert.Equal(data, ByteBufUtil.GetBytes(received));

                // Nothing is left, neither to feed nor to drain.
                plain.Clear();
                result = serverEngine.EngineUnwrap(enc, enc.ReadableBytes(), plain, jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.BUFFER_UNDERFLOW, result.GetStatus());
                Assert.Equal(0, result.BytesConsumed());
                Assert.Equal(0, result.BytesProduced());
            }
            finally
            {
                enc.Release();
                received.Release();
                plain.Release();
                empty.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapHeapBuffersCopiedInPartsInOrder(SSLEngineTestParam param)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            byte[] data = new byte[4 * SslHandler.MAX_PLAINTEXT_LENGTH];
            Random.Shared.NextBytes(data);
            ByteBuf enc = WrapIntoHeapBuffer(client, data, 256);
            ByteBuf plain = Unpooled.DirectBuffer(data.Length, data.Length);

            try
            {
                int encLength = enc.ReadableBytes();
                ByteBuf first = enc.Duplicate().WriterIndex(encLength - 512);
                ByteBuf second = enc.Duplicate().ReaderIndex(encLength - 512);

                // The small records exceed the overhead allowed for four full records.
                SslHandler serverEngine = server.Pipeline().Get<SslHandler>();
                Assert.True(first.ReadableBytes() >
                        data.Length + data.Length / SslHandler.MAX_PLAINTEXT_LENGTH * serverEngine.MaxWrapOverhead());

                // The first buffer must still be decrypted before the second one.
                SslHandler.EngineResult result = serverEngine.EngineUnwrap(new[] { first, second }, plain,
                        jdkCompatibilityMode: false);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(encLength, result.BytesConsumed());
                Assert.Equal(data.Length, result.BytesProduced());
                Assert.Equal(data, ByteBufUtil.GetBytes(plain));
            }
            finally
            {
                enc.Release();
                plain.Release();
            }
        });
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapRandomRecordsIntoRandomBuffersJDKCompatibilityModeOn(SSLEngineTestParam param)
    {
        UnwrapRandomRecordsIntoRandomBuffers(param, jdkCompatibilityMode: true);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestUnwrapRandomRecordsIntoRandomBuffersJDKCompatibilityModeOff(SSLEngineTestParam param)
    {
        UnwrapRandomRecordsIntoRandomBuffers(param, jdkCompatibilityMode: false);
    }

    private void UnwrapRandomRecordsIntoRandomBuffers(SSLEngineTestParam param, bool jdkCompatibilityMode)
    {
        WithEmbeddedTlsPeers(param, (client, server) =>
        {
            SslHandler clientEngine = client.Pipeline().Get<SslHandler>();
            SslHandler serverEngine = server.Pipeline().Get<SslHandler>();

            for (int seed = 0; seed < 10; seed++)
            {
                UnwrapRandomRecords(param.Type(), seed, clientEngine, serverEngine, jdkCompatibilityMode);
            }
        });
    }

    private static void UnwrapRandomRecords(BufferType type, int seed, SslHandler client, SslHandler server,
            bool jdkCompatibilityMode)
    {
        var random = new SplittableRandom(seed);
        int[] recordLengths = new int[1 + random.NextInt(16)];
        int plaintextLength = 0;
        for (int i = 0; i < recordLengths.Length; i++)
        {
            recordLengths[i] = random.NextInt(4) switch
            {
                0 => 1 + random.NextInt(64),
                1 => 1 + random.NextInt(2048),
                2 => SslHandler.MAX_PLAINTEXT_LENGTH,
                _ => 1 + random.NextInt(SslHandler.MAX_PLAINTEXT_LENGTH)
            };
            plaintextLength += recordLengths[i];
        }

        byte[] plaintext = new byte[plaintextLength];
        random.NextBytes(plaintext);
        ByteBuf enc = Unpooled.Buffer(recordLengths.Length * SslHandler.PACKET_BUFFER_SIZE);
        ByteBuf source = Unpooled.WrappedBuffer(plaintext);
        byte[] wire;
        try
        {
            foreach (int recordLength in recordLengths)
            {
                SslHandler.EngineResult result = client.EngineWrap(source.ReadSlice(recordLength), enc);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(recordLength, result.BytesConsumed());
            }

            wire = ByteBufUtil.GetBytes(enc);
        }
        finally
        {
            source.Release();
            enc.Release();
        }

        byte[] received = new byte[plaintextLength];
        int written = 0;
        int consumed = 0;
        bool stalled = false;
        for (int call = 0; consumed < wire.Length || written < plaintextLength; call++)
        {
            string message = $"seed {seed}, call {call}, consumed {consumed} of {wire.Length}, " +
                    $"received {written} of {plaintextLength}";
            Assert.True(call < 10000, message);

            // After a stall, offer all remaining input and the space requested by the engine.
            int available = wire.Length - consumed;
            int length = stalled || random.NextBoolean() ? available : random.NextInt(available + 1);
            int applicationBufferSize = server.GetApplicationBufferSize();
            ByteBuf[] srcs = NewRandomSrcs(type, random, wire, consumed, length);
            ByteBuf[] dsts = NewRandomDsts(type, random, stalled ? applicationBufferSize : 0);

            try
            {
                int[] srcPositions = Positions(srcs, true);
                int[] dstPositions = Positions(dsts, false);
                int capacity = dsts.Sum(dst => dst.WritableBytes());
                bool mustMakeProgress = length == available && capacity >= applicationBufferSize;

                SslHandler.EngineResult result = server.EngineUnwrap(srcs, dsts, jdkCompatibilityMode);
                message += $", {result.GetStatus()}, consumed {result.BytesConsumed()}, produced {result.BytesProduced()}";
                Assert.True(result.GetStatus() is SslHandler.Status.OK or SslHandler.Status.BUFFER_OVERFLOW
                        or SslHandler.Status.BUFFER_UNDERFLOW, message);

                int srcBytes = 0;
                for (int i = 0; i < srcs.Length; i++)
                {
                    srcBytes += srcs[i].ReaderIndex() - srcPositions[i];
                }

                Assert.True(result.BytesConsumed() == srcBytes, message);
                int dstBytes = 0;
                for (int i = 0; i < dsts.Length; i++)
                {
                    int produced = dsts[i].WriterIndex() - dstPositions[i];
                    dstBytes += produced;
                    Assert.True(produced <= plaintextLength - written, message);
                    dsts[i].GetBytes(dstPositions[i], received.AsSpan(written, produced));
                    written += produced;
                }

                Assert.True(result.BytesProduced() == dstBytes, message);
                consumed += result.BytesConsumed();
                bool progress = result.BytesConsumed() > 0 || result.BytesProduced() > 0;
                Assert.True(progress || !mustMakeProgress, message);
                stalled = !progress;
            }
            finally
            {
                foreach (ByteBuf src in srcs)
                {
                    src.Release();
                }

                foreach (ByteBuf dst in dsts)
                {
                    dst.Release();
                }
            }
        }

        Assert.True(plaintext.AsSpan().SequenceEqual(received), $"seed {seed}");
    }

    private static ByteBuf[] NewRandomSrcs(BufferType type, SplittableRandom random, byte[] data, int offset, int length)
    {
        var srcs = new List<ByteBuf>();
        int remaining = length;
        do
        {
            int part = remaining == 0 || random.NextInt(8) == 0 ? 0 :
                    random.NextInt(4) == 0 ? remaining : 1 + random.NextInt(remaining);
            ByteBuf src = NewRandomBuffer(type, random, part);
            src.WriteBytes(data.AsSpan(offset, part));
            srcs.Add(src);
            offset += part;
            remaining -= part;
        } while (remaining > 0);

        return srcs.ToArray();
    }

    private static ByteBuf[] NewRandomDsts(BufferType type, SplittableRandom random, int minCapacity)
    {
        ByteBuf[] dsts = new ByteBuf[1 + random.NextInt(3)];
        int capacity = 0;
        for (int i = 0; i < dsts.Length; i++)
        {
            int dstCapacity = random.NextInt(5) switch
            {
                0 => random.NextInt(17),
                1 => 1 + random.NextInt(2048),
                2 => SslHandler.MAX_PLAINTEXT_LENGTH - 1 + random.NextInt(3),
                3 => SslHandler.MAX_RECORD_SIZE,
                _ => 1 + random.NextInt(4 * SslHandler.MAX_PLAINTEXT_LENGTH)
            };
            dsts[i] = NewRandomBuffer(type, random, dstCapacity);
            capacity += dstCapacity;
        }

        if (capacity < minCapacity)
        {
            dsts[^1].Release();
            dsts[^1] = NewRandomBuffer(type, random, minCapacity);
        }

        return dsts;
    }

    private static ByteBuf NewRandomBuffer(BufferType type, SplittableRandom random, int length)
    {
        int position = random.NextInt(16);
        bool direct = type == BufferType.Direct || type == BufferType.Mixed && random.NextBoolean();
        int capacity = position + length;
        ByteBuf buffer = direct ? Unpooled.DirectBuffer(capacity, capacity) : Unpooled.Buffer(capacity, capacity);
        return buffer.SetIndex(position, position);
    }

    private static int[] Positions(ByteBuf[] buffers, bool source)
    {
        int[] positions = new int[buffers.Length];
        for (int i = 0; i < buffers.Length; i++)
        {
            positions[i] = source ? buffers[i].ReaderIndex() : buffers[i].WriterIndex();
        }

        return positions;
    }

    // Match java.util.SplittableRandom so a seed reproduces the same records and buffer boundaries.
    private sealed class SplittableRandom(int seed)
    {
        private ulong state = (ulong) seed;

        private ulong NextSeed()
        {
            return unchecked(state += 0x9e3779b97f4a7c15UL);
        }

        private int NextInt()
        {
            unchecked
            {
                ulong z = NextSeed();
                z = (z ^ (z >> 33)) * 0x62a9d9ed799705f5UL;
                return (int) (((z ^ (z >> 28)) * 0xcb24d0a5c88c35b3UL) >> 32);
            }
        }

        internal int NextInt(int bound)
        {
            int value = NextInt();
            int mask = bound - 1;
            if ((bound & mask) == 0)
            {
                return value & mask;
            }

            int bits = value >>> 1;
            while (unchecked(bits + mask - bits % bound) < 0)
            {
                bits = NextInt() >>> 1;
            }

            return bits % bound;
        }

        internal bool NextBoolean()
        {
            return NextInt() < 0;
        }

        internal void NextBytes(byte[] data)
        {
            int i = 0;
            while (i < data.Length)
            {
                ulong z = NextSeed();
                z = unchecked((z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL);
                z = unchecked((z ^ (z >> 27)) * 0x94d049bb133111ebUL);
                z ^= z >> 31;
                for (int j = 0; j < sizeof(ulong) && i < data.Length; j++)
                {
                    data[i++] = unchecked((byte) z);
                    z >>= 8;
                }
            }
        }
    }

    // SslStream copies from the heap buffer through GetBytes instead of allocating a native BIO buffer.
    private sealed class CountingHeapByteBuf : UnpooledHeapByteBuf
    {
        internal long CopiedBytes;

        internal CountingHeapByteBuf(int capacity) : base(capacity, capacity)
        {
        }

        public override ByteBuf GetBytes(int index, Span<byte> destination)
        {
            CopiedBytes += destination.Length;
            return base.GetBytes(index, destination);
        }
    }

    private static CountingHeapByteBuf WrapIntoHeapBuffer(EmbeddedChannel client, byte[] data, int recordLength)
    {
        SslHandler engine = client.Pipeline().Get<SslHandler>();
        int maxOverhead = engine.MaxWrapOverhead();
        var enc = new CountingHeapByteBuf(data.Length / recordLength * (recordLength + maxOverhead));
        ByteBuf plain = Unpooled.WrappedBuffer(data);

        try
        {
            for (int offset = 0; offset < data.Length; offset += recordLength)
            {
                SslHandler.EngineResult result = engine.EngineWrap(plain.Slice(offset, recordLength), enc);
                Assert.Equal(SslHandler.Status.OK, result.GetStatus());
                Assert.Equal(recordLength, result.BytesConsumed());
            }

            return enc;
        }
        catch
        {
            enc.Release();
            throw;
        }
        finally
        {
            plain.Release();
        }
    }

    private static ByteBuf WrapFullRecord(EmbeddedChannel client, byte[] data)
    {
        ByteBuf plain = client.Alloc().Buffer(data.Length, data.Length).WriteBytes(data);
        ByteBuf enc = client.Alloc().Buffer(SslHandler.PACKET_BUFFER_SIZE, SslHandler.PACKET_BUFFER_SIZE);
        try
        {
            SslHandler.EngineResult result = client.Pipeline().Get<SslHandler>().EngineWrap(plain, enc);
            Assert.Equal(SslHandler.Status.OK, result.GetStatus());
            Assert.Equal(data.Length, result.BytesConsumed());
            Assert.True(enc.ReadableBytes() - SslUtils.SSL_RECORD_HEADER_LENGTH > SslHandler.MAX_PLAINTEXT_LENGTH);
            return enc;
        }
        catch
        {
            enc.Release();
            throw;
        }
        finally
        {
            plain.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestWrapDoesNotZeroOutSrc(SSLEngineTestParam param)
    {
        X509Bundle certificate = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(certificate.GetCertificate())
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .EndpointIdentificationAlgorithm(null)
                .Build());
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Protocols(param.Protocols())
                        .Ciphers(ciphers)
                        .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        const int length = 8 * 1024;
        ByteBuf plainServerOut = server.Alloc().Buffer(length, length);

        try
        {
            // Fill the whole buffer.
            for (int i = 0; i < length; i++)
            {
                plainServerOut.WriteByte(i);
            }

            await WriteAndVerifyReceived(plainServerOut.Retain(), server, clientLatch, clientReceiver);

            for (int i = 0; i < length; i++)
            {
                Assert.Equal((byte) i, plainServerOut.GetByte(i));
            }
        }
        finally
        {
            plainServerOut.Release();
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestBeginHandshakeAfterEngineClosed(SSLEngineTestParam param)
    {
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());
        using SslStream client = clientContext.NewHandler(UnpooledByteBufAllocator.Default).Engine();

        client.Dispose();

        SslClientAuthenticationOptions options = new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
        };
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ObjectDisposedException>(
                () => client.AuthenticateAsClientAsync(options, cancellationToken));
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestIncompatibleCiphers(SSLEngineTestParam param)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsAndroid(),
                "CipherSuitesPolicy is not supported on this platform.");
        Assert.SkipUnless(SslProvider.IsTlsv13Supported(SslClientProvider()) &&
                SslProvider.IsTlsv13Supported(SslServerProvider()), "TLSv1.3 is required.");

        X509Bundle certificate = GetCachedCertificate();
        string[] protocols = { SslProtocols.TLS_v1_3, SslProtocols.TLS_v1_2, "TLSv1" };
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .Protocols(protocols)
                .Ciphers(new[] { "TLS_AES_256_GCM_SHA384" })
                .SslProvider(SslClientProvider())
                .Build());
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .Protocols(protocols)
                        .Ciphers(new[] { "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256" })
                        .SslProvider(SslServerProvider())
                        .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAnyAsync<AuthenticationException>(
                () => clientSslHandshakeFuture.WaitAsync(cancellationToken));
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestGetCiphersuite(SSLEngineTestParam param)
    {
        (SslStream client, SslStream server) = await ConnectWithConfiguredProtocolsAndCiphers(param);

        TlsCipherSuite clientCipher = client.NegotiatedCipherSuite;
        TlsCipherSuite serverCipher = server.NegotiatedCipherSuite;
        Assert.Equal(clientCipher, serverCipher);
        Assert.Equal(param.Combo().cipher, clientCipher.ToString());
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestEnabledProtocolsAndCiphers(SSLEngineTestParam param)
    {
        (SslStream client, SslStream server) = await ConnectWithConfiguredProtocolsAndCiphers(param);

        Assert.Contains(ProtocolName(client.SslProtocol), param.Protocols());
        Assert.Contains(ProtocolName(server.SslProtocol), param.Protocols());
        Assert.Contains(client.NegotiatedCipherSuite.ToString(), clientSslCtx.CipherSuites());
        Assert.Contains(server.NegotiatedCipherSuite.ToString(), serverSslCtx.CipherSuites());
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestHandshakeCompletesWithNonContiguousProtocolsTLSv1_2CipherOnly(SSLEngineTestParam param)
    {
        return TestHandshakeWithTLSv1_2CipherOnly(param, IdentityCipherSuiteFilter.INSTANCE,
            TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestHandshakeCompletesWithoutFilteringSupportedCipher(SSLEngineTestParam param)
    {
        return TestHandshakeWithTLSv1_2CipherOnly(param, SupportedCipherSuiteFilter.INSTANCE,
            TestContext.Current.CancellationToken);
    }

    private async Task TestHandshakeWithTLSv1_2CipherOnly(SSLEngineTestParam param, ICipherSuiteFilter filter,
        CancellationToken cancellationToken)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsAndroid(),
            "CipherSuitesPolicy is not supported on this platform.");

        // With the JDK provider, Netty's nonContiguousProtocols selects TLS 1.2 only.
        string[] ciphers = [nameof(TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256)];
        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .Ciphers(ciphers, filter)
            .Protocols(SslProtocols.TLS_v1_2)
            .SslProvider(SslClientProvider())
            .Build());
        SslContext serverContext = WrapContext(param,
            SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                .Ciphers(ciphers, filter)
                .Protocols(SslProtocols.TLS_v1_2)
                .SslProvider(SslServerProvider())
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        await serverSslHandshakeFuture.WaitAsync(cancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestInvalidSNIIsIgnoredAndNotThrow(SSLEngineTestParam param)
    {
        X509Bundle certificate = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(SslClientProvider())
            .Protocols(param.Protocols())
            .Ciphers(ciphers)
            .Build());
        SslContext serverContext = WrapContext(param,
            SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext, "/invalid.path", 80);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        Assert.NotNull(client.Pipeline().Get<SslHandler>().ClientOptions());
        Assert.NotNull(server.Pipeline().Get<SslHandler>().ServerOptions());
    }

    private async Task<(SslStream Client, SslStream Server)> ConnectWithConfiguredProtocolsAndCiphers(
            SSLEngineTestParam param)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsAndroid(),
                "CipherSuitesPolicy is not supported on this platform.");

        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(param.Ciphers())
                .Build());
        SslContext serverContext = WrapContext(param,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Protocols(param.Protocols())
                        .Ciphers(param.Ciphers())
                        .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        return (client.Pipeline().Get<SslHandler>().Engine(), server.Pipeline().Get<SslHandler>().Engine());
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestBufferUnderflowPacketSizeDependency(SSLEngineTestParam param)
    {
        X509Bundle bundle = GetCachedCertificate();
        X509Certificate2 certificate = bundle.GetCertificate();
        AsymmetricAlgorithm key = (AsymmetricAlgorithm) bundle.GetKeyPair();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
                .KeyManager(key, certificate)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());
        SslContext serverContext = WrapContext(param, SslContextBuilder.ForServer(key, certificate)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .ClientAuth(ClientAuth.REQUIRE)
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext, "localhost");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAnyAsync<AuthenticationException>(
                () => clientSslHandshakeFuture.WaitAsync(cancellationToken));
    }

    [Fact(Timeout = 30000)]
    public async Task TestTLSv13DisabledIfNoValidCipherSuiteConfigured()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsAndroid(),
                "CipherSuitesPolicy is not supported on this platform.");

        // Use a TLSv12 cipher
        string[] ciphers = { "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256" };
        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(null, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Ciphers(ciphers)
                .Build());
        SslContext serverContext = WrapContext(null,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(SslServerProvider())
                        .Ciphers(ciphers)
                        .Build());

        await SetupHandlers(BufferType.Direct, false, serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        Assert.Equal(AuthSslProtocols.Tls12, client.Pipeline().Get<SslHandler>().Engine().SslProtocol);
        Assert.Equal(AuthSslProtocols.Tls12, server.Pipeline().Get<SslHandler>().Engine().SslProtocol);
    }

    [Fact(Timeout = 30000)]
    public async Task TestTLSv13EnabledIfNoCipherSuiteConfigured()
    {
        SslProvider clientProvider = SslClientProvider();
        SslProvider serverProvider = SslServerProvider();
        Assert.SkipUnless(SslProvider.IsTlsv13Supported(clientProvider) && SslProvider.IsTlsv13Supported(serverProvider),
                "TLSv1.3 is not supported by either client or server.");

        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(null, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(clientProvider)
                .Protocols(SslProtocols.TLS_v1_3)
                .Build());
        SslContext serverContext = WrapContext(null,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(serverProvider)
                        .Protocols(SslProtocols.TLS_v1_3)
                        .Build());

        // Doesn't matter what kind of buffertype is used for this test.
        await SetupHandlers(BufferType.Direct, false, serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        Assert.Equal(AuthSslProtocols.Tls13, client.Pipeline().Get<SslHandler>().Engine().SslProtocol);
        Assert.Equal(AuthSslProtocols.Tls13, server.Pipeline().Get<SslHandler>().Engine().SslProtocol);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithKeyManager(SSLEngineTestParam param)
    {
        return TestSessionLocalWhenNonMutual(param, true);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionLocalWhenNonMutualWithoutKeyManager(SSLEngineTestParam param)
    {
        return TestSessionLocalWhenNonMutual(param, false);
    }

    private static SslStreamCertificateContext NewKeyManagerFactory(X509Bundle ssc, SslProvider provider)
    {
        if (provider == SslProvider.JDK)
        {
            return NewKeyManagerFactory(ssc);
        }

        return SslStreamCertificateContext.Create(ssc.GetCertificate().CopyWithPrivateKey((RSA)ssc.GetKeyPair()), null, true);
    }

    private static SslStreamCertificateContext NewKeyManagerFactory(X509Bundle ssc)
    {
        return SslContext.BuildKeyManagerFactory(
            new[] { ssc.GetCertificate() }, null, (AsymmetricAlgorithm) ssc.GetKeyPair(), null, null, null);
    }

    private static X509Certificate LocalCertificate(SslHandler handler)
    {
        if (handler.OpenSslEngine() is not { } engine)
        {
            return handler.Engine().LocalCertificate;
        }

        var session = engine.GetSession();
        var chain = session.GetLocalCertificates();
        if (chain == null)
        {
            Assert.Null(session.GetLocalPrincipal());
            return null;
        }

        Assert.NotNull(session.GetLocalPrincipal());
        return Assert.Single(chain);
    }

    private async Task TestSessionLocalWhenNonMutual(SSLEngineTestParam param, bool useKeyManager)
    {
        X509Bundle ssc = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContextBuilder clientBuilder = SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers);

        FileInfo certificate = null;
        FileInfo privateKey = null;

        if (useKeyManager)
        {
            clientBuilder.KeyManager(NewKeyManagerFactory(ssc, SslClientProvider()));
        }
        else
        {
            certificate = ssc.ToTempCertChainPem();
            privateKey = ssc.ToTempPrivateKeyPem();
            clientBuilder.KeyManager(certificate, privateKey);
        }

        SslContext clientContext = WrapContext(param, clientBuilder.Build());
        SslContextBuilder serverBuilder;

        if (useKeyManager)
        {
            serverBuilder = SslContextBuilder.ForServer(NewKeyManagerFactory(ssc, SslServerProvider()));
        }
        else
        {
            serverBuilder = SslContextBuilder.ForServer(certificate, privateKey);
        }

        SslContext serverContext = WrapContext(param, serverBuilder
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .ClientAuth(ClientAuth.NONE)
                .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        SslHandler clientHandler = client.Pipeline().Get<SslHandler>();
        SslHandler serverHandler = server.Pipeline().Get<SslHandler>();
        Assert.Null(LocalCertificate(clientHandler));
        using var nativeCertificate = serverHandler.OpenSslEngine()?.GetSession().GetLocalCertificates()?[0];
        X509Certificate serverCertificate = nativeCertificate ?? serverHandler.Engine()?.LocalCertificate;
        Assert.NotNull(serverCertificate);
        if (serverHandler.OpenSslEngine() is { } serverEngine)
        {
            Assert.NotNull(serverEngine.GetSession().GetLocalPrincipal());
        }

        Assert.Equal(ssc.GetCertificate().Subject, serverCertificate.Subject);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestDefaultTLS1NotAcceptedByDefaultServer(SSLEngineTestParam param)
    {
        TestDefaultTLS1NotAcceptedByDefault(param, null, "TLSv1");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestDefaultTLS11NotAcceptedByDefaultServer(SSLEngineTestParam param)
    {
        TestDefaultTLS1NotAcceptedByDefault(param, null, "TLSv1.1");
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestDefaultTLS1NotAcceptedByDefaultClient(SSLEngineTestParam param)
    {
        TestDefaultTLS1NotAcceptedByDefault(param, "TLSv1", null);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public void TestDefaultTLS11NotAcceptedByDefaultClient(SSLEngineTestParam param)
    {
        TestDefaultTLS1NotAcceptedByDefault(param, "TLSv1.1", null);
    }

    private void TestDefaultTLS1NotAcceptedByDefault(SSLEngineTestParam param,
        string clientProtocol, string serverProtocol)
    {
        SslContextBuilder clientCtxBuilder = SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(SslClientProvider());

        if (clientProtocol != null)
        {
            clientCtxBuilder.Protocols(clientProtocol);
        }

        SslContext clientContext = WrapContext(param, clientCtxBuilder.Build());
        X509Bundle ssc = GetCachedCertificate();
        SslContextBuilder serverCtxBuilder = SslContextBuilder.ForServer(
                (AsymmetricAlgorithm) ssc.GetKeyPair(), ssc.GetCertificate())
            .SslProvider(SslServerProvider());

        if (serverProtocol != null)
        {
            serverCtxBuilder.Protocols(serverProtocol);
        }

        SslContext serverContext = WrapContext(param, serverCtxBuilder.Build());
        TestProtocolHandshake(param, clientContext, serverContext, true);
    }

    private static void TestProtocolHandshake(SSLEngineTestParam param, SslContext clientContext,
        SslContext serverContext, bool handshakeFails)
    {
        var alloc = new TestByteBufAllocator(UnpooledByteBufAllocator.Default, param.Type());
        SslHandler client = clientContext.NewHandler(alloc);
        SslHandler server = null;

        try
        {
            server = serverContext.NewHandler(alloc);

            if (handshakeFails)
            {
                Assert.ThrowsAny<AuthenticationException>(() =>
                    Handshake(alloc, client, server, TestContext.Current.CancellationToken));
            }
            else
            {
                Handshake(alloc, client, server, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            client.EngineDispose();
            server?.EngineDispose();
        }
    }

    [Fact(Timeout = 30000)]
    public async Task TestDefaultProtocolsIncludeTLSv13()
    {
        // Don't specify the protocols as we want to test the default selection.
        SslProvider clientProvider = SslClientProvider();
        SslProvider serverProvider = SslServerProvider();
        X509Bundle certificate = GetCachedCertificate();
        SslContext clientContext = WrapContext(null, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(clientProvider)
                .Build());
        SslContext serverContext = WrapContext(null,
                SslContextBuilder.ForServer((AsymmetricAlgorithm) certificate.GetKeyPair(), certificate.GetCertificate())
                        .SslProvider(serverProvider)
                        .Build());

        await SetupHandlers(BufferType.Direct, false, serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        Assert.Equal(SslProvider.IsTlsv13EnabledByDefault(clientProvider),
                client.Pipeline().Get<SslHandler>().Engine().SslProtocol == AuthSslProtocols.Tls13);
        Assert.Equal(SslProvider.IsTlsv13EnabledByDefault(serverProvider),
                server.Pipeline().Get<SslHandler>().Engine().SslProtocol == AuthSslProtocols.Tls13);
    }

    protected virtual SslContext WrapContext(SSLEngineTestParam param, SslContext context)
    {
        return context;
    }

    // CLR: testSSLSessionId: SSLSession.getId() of engines before and after an SSLEngine handshake(). Its comments:
    // This test only works for non TLSv1.3 for now
    // Before the handshake the id should have length == 0
    // With TLS1.3 we should see pseudo IDs and so these should never match.
    // After the handshake the client should have ticket ids
    // After the handshake the id should have length > 0

    // CLR: pingPongPacketsUntilSessionAllocation(): wrap/unwrap until the client session has an id. Its comment:
    // Allocate something which is big enough for sure

    [Theory]
    [MemberData(nameof(NewTestParams))]
    public void TestEnablingAnAlreadyDisabledSslProtocol(SSLEngineTestParam param)
    {
        FileInfo serverKeyFile = ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem");
        FileInfo serverCrtFile = ResourcesUtil.GetFile(GetType(), "test.crt");
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(serverCrtFile, serverKeyFile)
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());

        SslHandler handler = serverSslCtx.NewHandler(UnpooledByteBufAllocator.Default);
        using SslStream engine = handler.Engine();

        // Disable all protocols
        handler.SetEnabledProtocols(AuthSslProtocols.None);
        Assert.Equal(AuthSslProtocols.None, handler.ServerOptions().EnabledSslProtocols);

        // Enable a protocol that is currently disabled
        handler.SetEnabledProtocols(AuthSslProtocols.Tls12);
        Assert.Equal(AuthSslProtocols.Tls12, handler.ServerOptions().EnabledSslProtocols);
    }

    // CLR: handshake(type, delegate, clientEngine, serverEngine): the SSLEngine handshake loop (wrap/unwrap with handshake
    // status checks, delegated tasks and buffer growth). Its comments:
    // After the handshake completes it is possible we have more data that was send by the server as
    // the server will send session updates after the handshake. In this case continue to unwrap.
    // We need to special case conscrypt due a bug.
    // We need to ensure we feed all the data to the engine to not end up with a corrupted state.
    // This is especially important with TLS1.3 which may produce sessions after the "main handshake" is
    // done

    // CLR: increaseDstBuffer(...): grows a ByteBuffer of the handshake loop. Its comment:
    // We need to increase the destination buffer

    // CLR: cleanupClientSslEngine/cleanupServerSslEngine/unwrapEngine release an engine of newEngine that never joined a
    // pipeline (JdkSslEngine wrapper); their Javadoc:
    // Called when ever an SSLEngine is not wrapped by a {@link SslHandler} and inserted into a pipeline.

    // CLR: testUnwrapBehavior: two client wrap() records unwrapped by the server, with a BUFFER_OVERFLOW case. Its
    // comments:
    // create two TLS frames
    // first frame
    // second frame
    // send over to server
    // try with too small output buffer first (to check BUFFER_OVERFLOW case)
    // now with big enough buffer

    // TestSSLEngineUnwrapNoSslRecord: unwrap() of bytes that are no TLS record.

    // CLR: testCloseInboundAfterBeginHandshake: beginHandshake() then closeInbound(). Its comment:
    // See https://github.com/google/conscrypt/issues/839

    // CLR: testCloseNotifySequence: the close_notify exchange through closeOutbound(), wrap/unwrap results and
    // isInboundDone/isOutboundDone (assertEngineRemainsClosed checks the CLOSED results). Its comments:
    // This will produce a close_notify
    // Something still pending in the outbound buffer.
    // Now wrap and so drain the outbound buffer.
    // Need an UNWRAP to read the response of the close_notify
    // Outbound buffer should be drained now.
    // Need a WRAP to respond to the close_notify
    // Should have consumed the complete close_notify
    // UNWRAP/WRAP are not expected after this point
    // Ensure that calling wrap or unwrap again will not produce an SSLException

    // CLR: testDisableProtocols (helper testDisableProtocols(param, protocol, disabledProtocols)):
    // getSupportedProtocols/setEnabledProtocols/getEnabledProtocols of an engine. Its comment:
    // It's not allowed to set only PROTOCOL_SSL_V2_HELLO if using JDK SSLEngine.

    // CLR: testSessionCache, testSessionCacheTimeout and testSessionCacheSize (helpers invalidateSessionsAndAssert,
    // assertSessionCache, doHandshakeVerifyReusedAndClose, isSessionReused, currentSessionCacheSize,
    // closeOutboundAndInbound, assertSessionReusedForEngine): SslContext.sessionContext() (jvm-only-replaced), SSLSession
    // values and reuse after SSLEngine handshakes; SslStream has no session cache settings or resumption facts
    // (docs/handler-ssl-design.md, Known differences). Their comments:
    // server may use multiple sessions
    // We should see the previous stored value on session reuse.
    // This is broken in conscrypt.
    // TODO: Open an issue in the conscrypt project.
    // If we know for sure it was reused so the accessedTime needs to be larger.
    // Ensure we sleep 1ms in between as getLastAccessedTime() abd getCreationTime() are in milliseconds.
    // If we don't sleep and execution is very fast we will see test-failures once we go into the
    // reuse branch.
    // Ensure we allocate a bit more so we can fit in multiple packets. This is needed as we may call multiple
    // time wrap / unwrap in a for loop before we drain the buffer we are writing in.
    // call wrap till we produced all data
    // call unwrap till we consumed all data
    // Now close the inbound as well
    // Let's sleep for a bit more then 1 second so the cache should timeout the sessions.
    // As we have a cache size of 1 we should never have more then one session in the cache
    // We should at least reuse b.netty.io

    // CLR: the protected enum SessionReusedState of isSessionReused(SSLEngine); its Javadoc:
    // We know for sure that the session was not reused
    // The session might have been reused.
    // The session was reused.

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshake(SSLEngineTestParam param)
    {
        return TestSessionAfterHandshake0(param, false, false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeMutualAuth(SSLEngineTestParam param)
    {
        return TestSessionAfterHandshake0(param, false, true, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeKeyManagerFactory(SSLEngineTestParam param)
    {
        return TestSessionAfterHandshake0(param, true, false, TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public Task TestSessionAfterHandshakeKeyManagerFactoryMutualAuth(SSLEngineTestParam param)
    {
        return TestSessionAfterHandshake0(param, true, true, TestContext.Current.CancellationToken);
    }

    private static void CheckInteropSession(SslHandler client, SslHandler server, SSLEngineTestParam param,
        bool mutualAuth, ConcurrentQueue<object> trustChecks, X509Certificate2 cert)
    {
        string cipher = CheckSession(client, true);
        Assert.Equal(cipher, CheckSession(server, mutualAuth));
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())
        {
            Assert.Equal(param.Combo().cipher, cipher);
        }

        CheckIdentity(server, client, true);
        CheckIdentity(client, server, mutualAuth);

        string CheckSession(SslHandler handler, bool verified)
        {
            if (handler.OpenSslEngine() == null)
            {
                var stream = handler.Engine();
                Assert.Equal(param.Combo().protocol, ProtocolName(stream.SslProtocol));
                Assert.Equal(verified, trustChecks.Contains(stream));
                return stream.NegotiatedCipherSuite.ToString();
            }

            var session = handler.OpenSslEngine().GetSession();
            Assert.Equal(verified, trustChecks.Contains(session));
            Assert.Null(session.GetValue("key"));
            session.RemoveValue("key");
            Assert.Null(session.GetPeerHost());
            Assert.Equal(-1, session.GetPeerPort());
            Assert.True(session.GetCreationTime() > 0);
            Assert.Equal(session.GetCreationTime(), session.GetLastAccessedTime());
            Assert.Equal(param.Combo().protocol, session.GetProtocol());
            Assert.NotNull(session.GetId());
            Assert.True(session.GetApplicationBufferSize() > 0);
            Assert.True(session.GetPacketBufferSize() > 0);
            Assert.NotNull(session.GetSessionContext());
            if (verified)
            {
                Assert.Single(session.GetValueNames());
                Assert.Equal(true, session.GetValue("handshake"));
                session.RemoveValue("handshake");
            }

            Assert.Empty(session.GetValueNames());
            var value = new object();
            session.PutValue("test", value);
            Assert.Equal("test", Assert.Single(session.GetValueNames()));
            Assert.Same(value, session.GetValue("test"));
            session.RemoveValue("test");
            Assert.Empty(session.GetValueNames());
            return session.GetCipherSuite();
        }

        void CheckIdentity(SslHandler local, SslHandler remote, bool present)
        {
            var certificate = LocalCertificate(local);
            var peers = remote.PeerCertificates();
            try
            {
                if (!present)
                {
                    Assert.Null(certificate);
                    Assert.Null(peers);
                    if (remote.OpenSslEngine() is { } engine)
                    {
                        Assert.Throws<SslPeerUnverifiedException>(() => engine.GetSession().GetPeerPrincipal());
                    }
                    else
                    {
                        Assert.Null(remote.Engine().RemoteCertificate);
                    }

                    return;
                }

                Assert.NotNull(certificate);
                Assert.Equal(cert.RawData, certificate.GetRawCertData());
                Assert.Equal(cert.RawData, Assert.Single(peers).RawData);
                if (remote.OpenSslEngine() is { } native)
                {
                    Assert.Equal(cert.SubjectName.RawData, native.GetSession().GetPeerPrincipal().RawData);
                    using var legacy = Assert.Single(native.GetSession().GetPeerCertificateChain());
                    Assert.Equal(cert.RawData, legacy.GetRawCertData());
                }
                else
                {
                    Assert.Equal(cert.RawData, remote.Engine().RemoteCertificate.GetRawCertData());
                    Assert.Equal(certificate.Subject, remote.Engine().RemoteCertificate.Subject);
                }
            }
            finally
            {
                if (local.OpenSslEngine() != null)
                {
                    certificate?.Dispose();
                }

                if (remote.OpenSslEngine() != null && peers != null)
                {
                    foreach (var peer in peers)
                    {
                        peer.Dispose();
                    }
                }
            }
        }
    }

    // SslStream exposes the negotiated connection and certificates, but no JSSE session values or metadata.
    private async Task TestSessionAfterHandshake0(SSLEngineTestParam param, bool useKeyManagerFactory,
        bool mutualAuth, CancellationToken cancellationToken)
    {
        X509Bundle ssc = GetCachedCertificate();
        SslStreamCertificateContext kmf = useKeyManagerFactory ? NewKeyManagerFactory(ssc, SslServerProvider()) : null;
        SslContextBuilder clientContextBuilder = SslContextBuilder.ForClient();

        if (mutualAuth)
        {
            if (kmf != null)
            {
                clientContextBuilder.KeyManager(SslClientProvider() == SslServerProvider() ? kmf : NewKeyManagerFactory(ssc, SslClientProvider()));
            }
            else
            {
                clientContextBuilder.KeyManager((AsymmetricAlgorithm) ssc.GetKeyPair(), ssc.GetCertificate());
            }
        }

        _checkInitialSession = true;
        ConcurrentQueue<object> trustChecks = new ConcurrentQueue<object>();
        RemoteCertificateValidationCallback tmf = (sender, _, _, _) =>
        {
            if (sender is SSL.Connection ssl)
            {
                var session = ssl.ExtendedSession.Engine.GetHandshakeSession();
                Assert.Empty(session.GetValueNames());
                session.PutValue("handshake", true);
                sender = session;
            }

            trustChecks.Enqueue(sender);
            return true;
        };

        bool useSystemCiphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid();
        IList<string> ciphers = useSystemCiphers ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, clientContextBuilder
            .TrustManager(tmf)
            .SslProvider(SslClientProvider())
            .Protocols(param.Protocols())
            .Ciphers(ciphers)
            .Build());

        SslContextBuilder serverContextBuilder = kmf != null
            ? SslContextBuilder.ForServer(kmf)
            : SslContextBuilder.ForServer(ssc.ToTempCertChainPem(), ssc.ToTempPrivateKeyPem());

        if (mutualAuth)
        {
            serverContextBuilder.ClientAuth(ClientAuth.REQUIRE);
        }

        SslContext serverContext = WrapContext(param, serverContextBuilder
            .TrustManager(tmf)
            .SslProvider(SslServerProvider())
            .Protocols(param.Protocols())
            .Ciphers(ciphers)
            .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        IChannel client = await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);
        SslHandler clientHandler = client.Pipeline().Get<SslHandler>();
        SslHandler serverHandler = server.Pipeline().Get<SslHandler>();
        if (clientHandler.OpenSslEngine() != null || serverHandler.OpenSslEngine() != null)
        {
            CheckInteropSession(clientHandler, serverHandler, param, mutualAuth, trustChecks, ssc.GetCertificate());
            return;
        }

        SslStream clientSession = clientHandler.Engine();
        SslStream serverSession = serverHandler.Engine();

        Assert.Equal(param.Combo().protocol, ProtocolName(clientSession.SslProtocol));
        Assert.Equal(param.Combo().protocol, ProtocolName(serverSession.SslProtocol));
        Assert.Equal(clientSession.NegotiatedCipherSuite, serverSession.NegotiatedCipherSuite);

        if (useSystemCiphers)
        {
            // These platforms do not support CipherSuitesPolicy.
            Assert.Contains(clientSession.NegotiatedCipherSuite.ToString(), clientContext.CipherSuites());
            Assert.Contains(serverSession.NegotiatedCipherSuite.ToString(), serverContext.CipherSuites());
        }
        else
        {
            Assert.Equal(param.Combo().cipher, clientSession.NegotiatedCipherSuite.ToString());
            Assert.Equal(param.Combo().cipher, serverSession.NegotiatedCipherSuite.ToString());
        }

        Assert.Contains(clientSession, trustChecks);

        // Server trust manager factory is only called if server authenticates clients.
        if (mutualAuth)
        {
            Assert.Contains(serverSession, trustChecks);
        }
        else
        {
            Assert.DoesNotContain(serverSession, trustChecks);
        }

        X509Certificate serverLocal = serverSession.LocalCertificate;
        Assert.NotNull(serverLocal);
        Assert.Equal(ssc.GetCertificate().RawData, serverLocal.GetRawCertData());
        Assert.NotNull(serverLocal.Subject);

        if (mutualAuth)
        {
            X509Certificate clientLocal = clientSession.LocalCertificate;
            Assert.NotNull(clientLocal);
            Assert.Equal(clientLocal.GetRawCertData(), Assert.Single(serverHandler.PeerCertificates()).RawData);
            Assert.Equal(clientLocal.GetRawCertData(), serverSession.RemoteCertificate.GetRawCertData());
            Assert.NotNull(clientLocal.Subject);
            Assert.Equal(clientLocal.Subject, serverSession.RemoteCertificate.Subject);
        }
        else
        {
            Assert.Null(clientSession.LocalCertificate);
            Assert.Null(serverHandler.PeerCertificates());
            Assert.Null(serverSession.RemoteCertificate);
        }

        Assert.Equal(serverLocal.GetRawCertData(), Assert.Single(clientHandler.PeerCertificates()).RawData);
        Assert.Equal(serverLocal.GetRawCertData(), clientSession.RemoteCertificate.GetRawCertData());
        Assert.Equal(serverLocal.Subject, clientSession.RemoteCertificate.Subject);
    }

    [Theory(Timeout = 30000)]
    [InlineData(SslProtocols.TLS_v1_2, "host_name.example.com", false)]
    [InlineData(SslProtocols.TLS_v1_3, "host_name.example.com", false)]
    [InlineData(SslProtocols.TLS_v1_2, "HostName.Example.COM", true)]
    [InlineData(SslProtocols.TLS_v1_3, "HostName.Example.COM", true)]
    // Always rejected by the SNIHostName byte constructor (empty label).
    [InlineData(SslProtocols.TLS_v1_2, "example..com", false)]
    [InlineData(SslProtocols.TLS_v1_3, "example..com", false)]
    [InlineData(SslProtocols.TLS_v1_2, null, false)]
    [InlineData(SslProtocols.TLS_v1_3, null, false)]
    public async Task TestRequestedServerNames(string protocol, string hostname, bool validHostname)
    {
        if (protocol == SslProtocols.TLS_v1_3)
        {
            Assert.SkipUnless(SslProvider.IsTlsv13Supported(SslServerProvider()), "TLSv1.3 is not supported");
        }

        X509Bundle certificate = GetCachedCertificate();
        SslStreamCertificateContext keyManagerFactory = NewKeyManagerFactory(certificate);
        SslContext serverContext = SslContextBuilder.ForServer(keyManagerFactory)
            .SslProvider(SslServerProvider())
            .Protocols(protocol)
            .Build();
        SslContextBuilder clientBuilder = SslContextBuilder.ForClient()
            .TrustManager(certificate.GetCertificate())
            .SslProvider(SslClientProvider())
            .EndpointIdentificationAlgorithm(null)
            .Protocols(protocol);

        if (hostname != null)
        {
            clientBuilder.ServerName(hostname);
        }

        await SetupHandlers(BufferType.Direct, false, serverContext, clientBuilder.Build());
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await clientSslHandshakeFuture.WaitAsync(cancellationToken);
        IChannel server = await serverSslHandshakeFuture.WaitAsync(cancellationToken);

        // SslStream exposes the received host_name as a single string.
        string name = server.Pipeline().Get<SslHandler>().Engine().TargetHostName;
        if (hostname == null)
        {
            Assert.True(string.IsNullOrEmpty(name));
        }
        else
        {
            Assert.Equal(Encoding.UTF8.GetBytes(hostname), Encoding.UTF8.GetBytes(name));

            if (validHostname)
            {
                Assert.Equal(hostname.ToLowerInvariant(), name, ignoreCase: true);
                Assert.Equal(hostname, name);
            }
        }
    }

    [Theory(Timeout = 30000)]
    [MemberData(nameof(NewTestParams))]
    public async Task TestNoKeyFound(SSLEngineTestParam param)
    {
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        SslContext clientContext = WrapContext(param, SslContextBuilder.ForClient()
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .SslProvider(SslClientProvider())
            .Protocols(param.Protocols())
            .Ciphers(ciphers)
            .Build());

        TaskCompletionSource selectionAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SslContext serverContext = WrapContext(param, SslContextBuilder.ForServer((_, _) =>
            {
                selectionAttempted.TrySetResult();
                return null;
            })
            .SslProvider(SslServerProvider())
            .Protocols(param.Protocols())
            .Ciphers(ciphers)
            .Build());

        await SetupHandlers(param.Type(), param.Delegate(), serverContext, clientContext);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await selectionAttempted.Task.WaitAsync(cancellationToken);
        await Assert.ThrowsAnyAsync<AuthenticationException>(
            () => serverSslHandshakeFuture.WaitAsync(cancellationToken));
    }

    // CLR: mustCallResumeTrustedOnSessionResumption, mustFailHandshakePromiseIfResumeServerTrustedThrows,
    // mustFailHandshakePromiseIfResumeClientTrustedThrows and
    // mustNotCallResumeWhenClientAuthIsOptionalAndNoClientCertIsProvided (helpers buildClientSslContextForMTLS,
    // buildServerSslContextForMTLS, SessionValueSettingTrustManager): the ResumableX509ExtendedTrustManager callbacks on
    // session resumption (jvm-only-replaced: SslStream reports no resumed session) and SSLSession values of
    // getHandshakeSession()/getSession(). Their comments:
    // Wait for exception to propagate.
    // Client provides no certificate!
    // Client auth is OPTIONAL!

    // CLR: testMasterKeyLogging: SslMasterKeyHandler (jvm-only-replaced: the JDK master secret is read by reflection;
    // SslStream writes SSLKEYLOGFILE only on Linux) with a JSSE SSLSocket client. Its comments:
    /*
     * At the moment master key logging is not supported for conscrypt
     */
    /*
     * The JDK SSL engine master key retrieval relies on being able to set field access to true.
     * That is not available in JDK9+
     */

    [Fact(Timeout = 30000)]
    public void TestExtraDataInLastSrcBufferForClientUnwrap()
    {
        TestExtraDataInLastSrcBufferForClientUnwrap0(true, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 30000)]
    public void TestExtraDataInLastSrcBufferForClientUnwrapNonjdkCompatabilityMode()
    {
        TestExtraDataInLastSrcBufferForClientUnwrap0(false, TestContext.Current.CancellationToken);
    }

    private void TestExtraDataInLastSrcBufferForClientUnwrap0(bool jdkCompatibilityMode, CancellationToken cancellationToken)
    {
        var param = new SSLEngineTestParam(BufferType.Direct, ProtocolCipherCombo.Tlsv12(), false);
        X509Bundle ssc = GetCachedCertificate();
        IList<string> ciphers = OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? null : param.Ciphers();
        clientSslCtx = WrapContext(param, SslContextBuilder.ForClient()
                .TrustManager(InsecureTrustManagerFactory.INSTANCE)
                .SslProvider(SslClientProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .Build());
        serverSslCtx = WrapContext(param, SslContextBuilder.ForServer(
                        (AsymmetricAlgorithm) ssc.GetKeyPair(), ssc.GetCertificate())
                .SslProvider(SslServerProvider())
                .Protocols(param.Protocols())
                .Ciphers(ciphers)
                .ClientAuth(ClientAuth.NONE)
                .Build());

        var alloc = new TestByteBufAllocator(UnpooledByteBufAllocator.Default, param.Type());
        SslHandler clientEngine = clientSslCtx.NewHandler(alloc);
        SslHandler serverEngine = serverSslCtx.NewHandler(alloc);
        try
        {
            Handshake(alloc, clientEngine, serverEngine, cancellationToken, jdkCompatibilityMode, true);
        }
        finally
        {
            clientEngine.EngineDispose();
            serverEngine.EngineDispose();
        }
    }

    private static void Handshake(IByteBufAllocator alloc, SslHandler clientEngine, SslHandler serverEngine,
        CancellationToken cancellationToken, bool jdkCompatibilityMode = true, bool extraData = false)
    {
        ByteBuf cToS = alloc.Buffer(SslHandler.PACKET_BUFFER_SIZE);
        // The last server handshake record and the application record must fit together.
        ByteBuf sToC = alloc.Buffer(SslHandler.PACKET_BUFFER_SIZE * (extraData ? 2 : 1));
        ByteBuf serverAppReadBuffer = alloc.Buffer(serverEngine.GetApplicationBufferSize());
        ByteBuf clientAppReadBuffer = alloc.Buffer(clientEngine.GetApplicationBufferSize());
        ByteBuf empty = Unpooled.EmptyBuffer;
        ByteBuf data = extraData ? Unpooled.WrappedBuffer(new byte[8]) : null;

        try
        {
            bool clientHandshakeFinished = false;
            bool serverHandshakeFinished = false;
            Assert.Equal(SslHandler.HandshakeStatus.NOT_HANDSHAKING, clientEngine.EngineGetHandshakeStatus());
            Assert.Equal(SslHandler.HandshakeStatus.NOT_HANDSHAKING, serverEngine.EngineGetHandshakeStatus());

            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                int cToSPos = cToS.WriterIndex();
                int sToCPos = sToC.WriterIndex();

                if (!clientHandshakeFinished)
                {
                    SslHandler.EngineResult clientResult = clientEngine.EngineWrap(empty, cToS, jdkCompatibilityMode);
                    Assert.Equal(empty.ReadableBytes(), clientResult.BytesConsumed());
                    Assert.Equal(cToS.WriterIndex() - cToSPos, clientResult.BytesProduced());
                    clientHandshakeFinished = AssertHandshakeStatus(clientEngine, clientResult);

                    if (clientResult.GetStatus() == SslHandler.Status.BUFFER_OVERFLOW)
                    {
                        IncreaseDstBuffer(SslHandler.PACKET_BUFFER_SIZE, cToS);
                    }
                }

                if (!serverHandshakeFinished)
                {
                    SslHandler.EngineResult serverResult = serverEngine.EngineWrap(empty, sToC, jdkCompatibilityMode);
                    Assert.Equal(empty.ReadableBytes(), serverResult.BytesConsumed());
                    Assert.Equal(sToC.WriterIndex() - sToCPos, serverResult.BytesProduced());

                    if (AssertHandshakeStatus(serverEngine, serverResult))
                    {
                        serverHandshakeFinished = true;

                        if (extraData)
                        {
                            // The client must observe FINISHED before it unwraps this extra record.
                            serverResult = serverEngine.EngineWrap(data, sToC, jdkCompatibilityMode);
                            Assert.Equal(8, serverResult.BytesConsumed());
                        }
                    }

                    if (serverResult.GetStatus() == SslHandler.Status.BUFFER_OVERFLOW)
                    {
                        IncreaseDstBuffer(SslHandler.PACKET_BUFFER_SIZE, sToC);
                    }
                }

                cToSPos = cToS.ReaderIndex();
                sToCPos = sToC.ReaderIndex();

                // TLS 1.3 can send session updates after the handshake completes.
                if (sToC.IsReadable() && (!clientHandshakeFinished ||
                    (!extraData && clientEngine.Engine().SslProtocol == AuthSslProtocols.Tls13)))
                {
                    int clientAppReadBufferPos = clientAppReadBuffer.WriterIndex();
                    SslHandler.EngineResult clientResult = clientEngine.EngineUnwrap(
                            new[] { sToC }, clientAppReadBuffer, jdkCompatibilityMode);
                    Assert.Equal(sToC.ReaderIndex() - sToCPos, clientResult.BytesConsumed());
                    Assert.Equal(clientAppReadBuffer.WriterIndex() - clientAppReadBufferPos, clientResult.BytesProduced());
                    Assert.Equal(0, clientAppReadBuffer.WriterIndex());

                    if (AssertHandshakeStatus(clientEngine, clientResult))
                    {
                        clientHandshakeFinished = true;
                    }
                    else
                    {
                        Assert.Equal(0, clientAppReadBuffer.WriterIndex() - clientAppReadBufferPos);
                    }

                    if (clientResult.GetStatus() == SslHandler.Status.BUFFER_OVERFLOW)
                    {
                        IncreaseDstBuffer(clientEngine.GetApplicationBufferSize(), clientAppReadBuffer);
                    }
                }
                else if (clientHandshakeFinished && !extraData)
                {
                    Assert.Equal(0, sToC.ReadableBytes());
                }

                if (!serverHandshakeFinished && cToS.IsReadable())
                {
                    int serverAppReadBufferPos = serverAppReadBuffer.WriterIndex();
                    SslHandler.EngineResult serverResult = serverEngine.EngineUnwrap(
                            new[] { cToS }, serverAppReadBuffer, jdkCompatibilityMode);
                    Assert.Equal(cToS.ReaderIndex() - cToSPos, serverResult.BytesConsumed());
                    Assert.Equal(serverAppReadBuffer.WriterIndex() - serverAppReadBufferPos, serverResult.BytesProduced());
                    Assert.Equal(0, serverAppReadBuffer.WriterIndex());
                    serverHandshakeFinished = AssertHandshakeStatus(serverEngine, serverResult);

                    if (serverResult.GetStatus() == SslHandler.Status.BUFFER_OVERFLOW)
                    {
                        IncreaseDstBuffer(serverEngine.GetApplicationBufferSize(), serverAppReadBuffer);
                    }
                }
                else if (serverHandshakeFinished && !extraData)
                {
                    Assert.False(cToS.IsReadable());
                }

                cToS.DiscardReadBytes();
                sToC.DiscardReadBytes();
                serverAppReadBuffer.Clear();
                clientAppReadBuffer.Clear();
            } while (!clientHandshakeFinished || !serverHandshakeFinished ||
                    (!extraData && (cToS.IsReadable() || sToC.IsReadable())));
        }
        finally
        {
            cToS.Release();
            sToC.Release();
            serverAppReadBuffer.Release();
            clientAppReadBuffer.Release();
            data?.Release();
        }
    }

    private static void IncreaseDstBuffer(int maxBufferSize, ByteBuf dstBuffer)
    {
        Assert.SkipWhen(maxBufferSize == dstBuffer.WritableBytes(), "Destination already has the requested space.");
        dstBuffer.Capacity(maxBufferSize + dstBuffer.WriterIndex());
    }

    private static bool AssertHandshakeStatus(SslHandler engine, SslHandler.EngineResult result)
    {
        if (result.GetHandshakeStatus() == SslHandler.HandshakeStatus.FINISHED)
        {
            Assert.Equal(SslHandler.HandshakeStatus.NOT_HANDSHAKING, engine.EngineGetHandshakeStatus());
            return true;
        }

        return false;
    }
}
