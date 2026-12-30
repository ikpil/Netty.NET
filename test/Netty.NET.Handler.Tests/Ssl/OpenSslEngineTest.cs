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
using System.Security.Cryptography;
using static Netty.NET.Handler.Ssl.SslHandler;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public abstract class OpenSslEngineTest
{
    private sealed class SSLSessionBindingEventValue : ISslSessionBindingListener
    {
        internal SslSessionBindingEvent BoundEvent;
        internal SslSessionBindingEvent UnboundEvent;

        public void ValueBound(SslSessionBindingEvent evt)
        {
            Assert.Null(BoundEvent);
            BoundEvent = evt;
        }

        public void ValueUnbound(SslSessionBindingEvent evt)
        {
            Assert.Null(UnboundEvent);
            UnboundEvent = evt;
        }
    }

    [Fact]
    public void TestSessionBindingEvent()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var contexts = new OpenSslSessionCacheTest.Contexts();
        var client = contexts.Client.NewEngine(UnpooledByteBufAllocator.Default);
        var server = contexts.Server.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            Handshake(client, server);
            var session = client.GetSession();
            Assert.Empty(session.GetValueNames());
            const string name = "name";
            const string name2 = "name2";
            var value1 = new SSLSessionBindingEventValue();
            session.PutValue(name, value1);
            AssertSSLSessionBindingEventValue(name, session, value1.BoundEvent);
            Assert.Null(value1.UnboundEvent);
            Assert.Single(session.GetValueNames());
            Assert.Same(value1, session.GetValue(name));

            session.PutValue(name2, "value");
            var value2 = new SSLSessionBindingEventValue();
            session.PutValue(name, value2);
            Assert.Equal(2, session.GetValueNames().Length);
            AssertSSLSessionBindingEventValue(name, session, value1.UnboundEvent);
            AssertSSLSessionBindingEventValue(name, session, value2.BoundEvent);
            Assert.Null(value2.UnboundEvent);
            Assert.Equal(2, session.GetValueNames().Length);

            session.RemoveValue(name);
            AssertSSLSessionBindingEventValue(name, session, value2.UnboundEvent);
            Assert.Single(session.GetValueNames());
            session.RemoveValue(name2);
        }
        finally
        {
            client.Release();
            server.Release();
        }
    }

    private static void AssertSSLSessionBindingEventValue(string name, ExtendedOpenSslSession session,
        SslSessionBindingEvent evt)
    {
        Assert.Equal(name, evt.Name);
        Assert.Same(session, evt.Session);
        Assert.Same(session, evt.Source);
    }

    [Fact]
    public void TestEnabledProtocolsAreNotSharedBetweenEngines()
    {
        Assert.SkipUnless(OpenSsl.IsTlsv13Supported(), "TLSv1.3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            protocols: ["TLSv1.3", "TLSv1.2", "TLSv1.3"]);
        ReferenceCountedOpenSslEngine first = null;
        ReferenceCountedOpenSslEngine second = null;
        try
        {
            first = context.NewEngine(UnpooledByteBufAllocator.Default);
            second = context.NewEngine(UnpooledByteBufAllocator.Default);
            string[] contextProtocols = ["SSLv2Hello", "TLSv1.3", "TLSv1.2"];
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            Array.Fill(first.GetEnabledProtocols(), "modified");
            Assert.Equal(contextProtocols, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            first.SetEnabledProtocols(["TLSv1.2", "TLSv1.2"]);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, first.GetEnabledProtocols());
            Assert.Equal(contextProtocols, second.GetEnabledProtocols());

            var third = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                Assert.Equal(contextProtocols, third.GetEnabledProtocols());
            }
            finally
            {
                third.Release();
            }
        }
        finally
        {
            first?.Release();
            second?.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256", "TLSv1.2")]
    [InlineData("TLS_AES_128_GCM_SHA256", "TLSv1.3")]
    public void TestEnablingAnAlreadyDisabledSslProtocol(string cipher, string protocol)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var key = SslContext.ToPrivateKey(ResourcesUtil.GetFile(GetType(), "test_unencrypted.pem"), null);
        var chain = SslContext.ToX509Certificates(ResourcesUtil.GetFile(GetType(), "test.crt"));
        var context = new ReferenceCountedOpenSslServerContext(keyCertChain: chain, key: key,
            ciphers: [cipher], protocols: [protocol]);
        var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
        try
        {
            engine.SetEnabledProtocols([]);
            Assert.Equal(new[] { "SSLv2Hello" }, engine.GetEnabledProtocols());
            engine.SetEnabledProtocols(["TLSv1.2"]);
            var enabled = engine.GetEnabledProtocols();
            Assert.Equal(2, enabled.Length);
            Assert.Equal(new[] { "SSLv2Hello", "TLSv1.2" }, enabled);
        }
        finally
        {
            engine.CloseInbound();
            engine.CloseOutbound();
            engine.Release();
            context.Release();
            foreach (var cert in chain)
            {
                cert.Dispose();
            }
        }
    }

    private protected static int Handshake(ReferenceCountedOpenSslEngine client, ReferenceCountedOpenSslEngine server)
    {
        Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, client.GetHandshakeStatus());
        Assert.Equal(HandshakeStatus.NOT_HANDSHAKING, server.GetHandshakeStatus());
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
        return tasks;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestWrapBuffersNoWritePendingError(bool compatibility)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var contexts = new OpenSslSessionCacheTest.Contexts();
        var client = contexts.Client.NewEngine0(UnpooledByteBufAllocator.Default, "localhost", 443, compatibility);
        var server = contexts.Server.NewEngine0(UnpooledByteBufAllocator.Default, null, -1, compatibility);
        try
        {
            Handshake(client, server);
            byte[] src = RandomNumberGenerator.GetBytes(1024 * 10);
            byte[] dst = new byte[1];
            for (int i = 0; i < 100; i++)
            {
                Assert.Equal(Status.BUFFER_OVERFLOW, client.Wrap(src, dst).GetStatus());
            }
        }
        finally
        {
            client.Release();
            server.Release();
        }
    }

    private protected static int Pump(ReferenceCountedOpenSslEngine sender, ReferenceCountedOpenSslEngine receiver)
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
}
