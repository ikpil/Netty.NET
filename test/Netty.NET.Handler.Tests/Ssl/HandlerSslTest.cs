/*
 * Copyright 2024 The Netty Project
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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Handler.Tests.Ssl;

public class HandlerSslTest
{
    [Fact]
    public async Task TestSimpleJdkProvider()
    {
        const string expectedHost = "localhost";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        X509Bundle signedCert = new CertificateBuilder()
            .Subject("CN=" + expectedHost)
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        using X509Certificate2 certificate = signedCert.GetCertificate();
        using var key = (AsymmetricAlgorithm)signedCert.GetKeyPair();

        SslContext serverSslContext = SslContextBuilder.ForServer(key, certificate)
            .SslProvider(SslProvider.JDK)
            .TrustManager(InsecureTrustManagerFactory.INSTANCE)
            .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
            .SessionCacheSize(0)
            .SessionTimeout(0)
            .Build();
        SslContext clientSslContext = SslContextBuilder.ForClient()
            .SslProvider(SslProvider.JDK)
            .TrustManager(signedCert.ToTrustManagerFactory())
            .Ciphers(null, IdentityCipherSuiteFilter.INSTANCE)
            .SessionCacheSize(0)
            .SessionTimeout(0)
            .EndpointIdentificationAlgorithm("HTTPS")
            .Build();

        var serverGroup = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var clientGroup = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var serverHandshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientHandshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IChannel server = null;
        IChannel serverConnection = null;
        IChannel client = null;

        try
        {
            server = await new ServerBootstrap()
                .Group(serverGroup)
                .Channel<NioServerSocketChannel>()
                .ChildHandler(new ActionChannelInitializer<IChannel>(channel =>
                {
                    serverConnection = channel;
                    channel.Pipeline().AddLast(serverSslContext.NewHandler(channel.Alloc()),
                        new HandshakeHandler(serverHandshake));
                }))
                .BindAsync(expectedHost, 0, cancellationToken);

            client = await new Bootstrap()
                .Group(clientGroup)
                .Channel<NioSocketChannel>()
                .Handler(new ActionChannelInitializer<IChannel>(channel =>
                {
                    channel.Pipeline().AddLast(clientSslContext.NewHandler(channel.Alloc(), expectedHost, 0),
                        new HandshakeHandler(clientHandshake));
                }))
                .ConnectAsync(server.LocalAddress(), cancellationToken);

            await clientHandshake.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            await serverHandshake.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
        finally
        {
            try
            {
                await Task.WhenAll(
                    client?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    serverConnection?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    server?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask);
            }
            finally
            {
                await Task.WhenAll(
                    clientGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5)),
                    serverGroup.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5)));
            }
        }
    }

    private sealed class HandshakeHandler(TaskCompletionSource handshake) : ChannelInboundHandlerAdapter
    {
        public override void UserEventTriggered(IChannelHandlerContext ctx, object evt)
        {
            if (evt is SslHandshakeCompletionEvent completion)
            {
                if (completion.IsSuccess())
                {
                    handshake.TrySetResult();
                }
                else
                {
                    handshake.TrySetException(completion.Cause());
                }
            }

            ctx.FireUserEventTriggered(evt);
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            handshake.TrySetException(cause);
            ctx.FireExceptionCaught(cause);
        }
    }
}
