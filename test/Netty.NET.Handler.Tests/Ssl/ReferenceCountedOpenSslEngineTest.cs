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

using System;
using System.Security.Authentication;
using System.Security.Cryptography;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Ssl.SslHandler;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class ReferenceCountedOpenSslEngineTest : OpenSslEngineTest
{
    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void TestNotLeakOnException(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        try
        {
            Assert.Throws<ArgumentNullException>(() => context.NewEngine(null));
            Assert.Equal(1, context.RefCnt());
        }
        finally
        {
            Assert.True(context.Release());
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256")]
    [InlineData("TLS_AES_128_GCM_SHA256")]
    public void ParentContextIsRetainedByChildEngines(string cipher)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext(ciphers: [cipher]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        Assert.Equal(2, context.RefCnt());
        context.Release();
        Assert.Equal(1, context.RefCnt());
        engine.Release();
        Assert.Equal(0, context.RefCnt());
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2", false)]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2", true)]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3", false)]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3", true)]
    public void HandshakeAndTransfer(string cipher, string protocol, bool useTasks)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key,
            ciphers: [cipher], useTasks: useTasks);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "localhost",
            ciphers: [cipher], useTasks: useTasks);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "localhost", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            client.SetEnabledCipherSuites([cipher]);
            Assert.Contains(cipher, client.GetEnabledCipherSuites());
            Assert.Contains(cipher, client.GetSupportedCipherSuites());
            Assert.Contains(protocol, client.GetSupportedProtocols());
            client.BeginHandshake();
            server.BeginHandshake();
            int tasks = 0;
            for (int i = 0; i < 20; i++)
            {
                tasks += Pump(client, server);
                tasks += Pump(server, client);
                if (client.GetHandshakeStatus() == HandshakeStatus.NOT_HANDSHAKING &&
                    server.GetHandshakeStatus() == HandshakeStatus.NOT_HANDSHAKING)
                {
                    break;
                }
            }

            Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, client.GetHandshakeStatus());
            Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, server.GetHandshakeStatus());
            Assert.Equal(useTasks, tasks > 0);
            Assert.Equal(protocol, client.GetSession().Protocol);
            Assert.Equal(protocol, server.GetSession().Protocol);
            Assert.Equal(cipher, client.GetSession().CipherSuite);
            Assert.Equal(cert.RawData, Assert.Single(client.GetSession().PeerCertificates));
            Assert.Throws<AuthenticationException>(() => client.BeginHandshake());

            byte[] encrypted = new byte[32768];
            byte[] plain = new byte[32768];
            byte[] message = [10, 11, 12, 13];
            Assert.Equal(Status.BUFFER_OVERFLOW, client.Wrap(message, new byte[2]).GetStatus());
            var wrapped = client.Wrap(message, encrypted);
            Assert.Equal(message.Length, wrapped.BytesConsumed());
            var packet = encrypted.AsMemory(0, wrapped.BytesProduced());
            Assert.Equal(Status.BUFFER_UNDERFLOW, server.Unwrap(packet[..4], plain).GetStatus());
            Assert.Equal(Status.BUFFER_OVERFLOW, server.Unwrap(packet, new byte[1]).GetStatus());
            var unwrapped = server.Unwrap(packet, plain);
            Assert.Equal(packet.Length, unwrapped.BytesConsumed());
            Assert.Equal(message, plain[..unwrapped.BytesProduced()]);
            client.CloseOutbound();
            var close = client.Wrap([], encrypted);
            Assert.Equal(Status.CLOSED, close.GetStatus());
            Assert.True(close.BytesProduced() > 0);
            Assert.Equal(Status.CLOSED, server.Unwrap(encrypted.AsMemory(0, close.BytesProduced()), plain).GetStatus());
            Assert.True(server.IsInboundDone());
            var response = server.Wrap([], encrypted);
            Assert.True(response.BytesProduced() > 0);
            client.Unwrap(encrypted.AsMemory(0, response.BytesProduced()), plain);
            Assert.True(client.IsInboundDone());
            Assert.True(server.IsOutboundDone());
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    [Fact]
    public void SendVerificationAlertBeforeThrowing()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
            .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var cert = bundle.GetCertificate();
        using var key = (AsymmetricAlgorithm)bundle.GetKeyPair();
        var serverCtx = new ReferenceCountedOpenSslServerContext(keyCertChain: [cert], key: key, useTasks: false);
        var clientCtx = new ReferenceCountedOpenSslClientContext([cert], targetHost: "wrong.example", useTasks: false);
        var client = clientCtx.NewEngine(UnpooledByteBufAllocator.Default, "wrong.example", 443);
        var server = serverCtx.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            client.BeginHandshake();
            server.BeginHandshake();
            Pump(client, server);
            byte[] buffer = new byte[65536];
            byte[] plain = new byte[65536];
            var output = server.Wrap([], buffer);
            var input = buffer.AsMemory(0, output.BytesProduced());
            while (!input.IsEmpty && client.GetHandshakeStatus() != HandshakeStatus.NEED_WRAP)
            {
                var read = client.Unwrap(input, plain);
                Assert.True(read.BytesConsumed() > 0);
                input = input[read.BytesConsumed()..];
            }

            Assert.Equal(HandshakeStatus.NEED_WRAP, client.GetHandshakeStatus());
            var empty = client.Wrap([], Memory<byte>.Empty);
            Assert.Equal(Status.BUFFER_OVERFLOW, empty.GetStatus());
            Assert.Equal(HandshakeStatus.NEED_WRAP, empty.GetHandshakeStatus());
            Assert.Equal(0, empty.BytesConsumed());
            Assert.Equal(0, empty.BytesProduced());
            var alert = client.Wrap([], buffer);
            Assert.Equal(HandshakeStatus.NEED_WRAP, alert.GetHandshakeStatus());
            Assert.True(alert.BytesProduced() > 0);
            Assert.Throws<AuthenticationException>(() => client.Wrap([], buffer));
            Assert.Throws<AuthenticationException>(() => server.Unwrap(buffer.AsMemory(0, alert.BytesProduced()), plain));
        }
        finally
        {
            client.Release();
            server.Release();
            clientCtx.Release();
            serverCtx.Release();
        }
    }

    private static int Pump(ReferenceCountedOpenSslEngine sender, ReferenceCountedOpenSslEngine receiver)
    {
        int tasks = RunTasks(sender);
        byte[] output = new byte[65536];
        byte[] plaintext = new byte[65536];
        // SSLEngineTest.handshake wraps an empty source on every unfinished engine.
        if (sender.GetHandshakeStatus() != HandshakeStatus.NOT_HANDSHAKING)
        {
            var result = sender.Wrap([], output);
            Assert.Equal(0, result.BytesConsumed());
            var data = output.AsMemory(0, result.BytesProduced());
            while (!data.IsEmpty)
            {
                tasks += RunTasks(receiver);
                var read = receiver.Unwrap(data, plaintext);
                Assert.True(read.BytesConsumed() > 0, read.GetHandshakeStatus().ToString());
                Assert.Equal(0, read.BytesProduced());
                data = data[read.BytesConsumed()..];
            }
        }

        return tasks;
    }

    private static int RunTasks(ReferenceCountedOpenSslEngine engine)
    {
        int count = 0;
        while (engine.GetHandshakeStatus() == HandshakeStatus.NEED_TASK)
        {
            var task = engine.GetDelegatedTask();
            Assert.NotNull(task);
            Assert.Null(engine.GetDelegatedTask());
            task();
            count++;
        }

        return count;
    }

    [Fact]
    public void ShutdownDoesNotReleaseParentUntilDeallocation()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        var context = new ReferenceCountedOpenSslClientContext();
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default, "www.example.com", 443);
        var engines = context.Ctx.State.Engines;
        var pointer = engine.SslPointer();
        Assert.NotNull(engines.Get(pointer));
        Assert.False(context.Release());
        engine.Retain();
        engine.Shutdown();
        Assert.Null(engines.Get(pointer));
        Assert.Equal(IntPtr.Zero, engine.SslPointer());
        Assert.True(engine.IsInboundDone());
        Assert.True(engine.IsOutboundDone());
        Assert.False(engine.Release());
        Assert.Equal(1, context.RefCnt());
        Assert.True(engine.Release());
        Assert.Equal(0, context.RefCnt());
    }
}
