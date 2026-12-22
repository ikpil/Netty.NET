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
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1069 // The xUnit Timeout bounds the Runner body, whose waits have no timeout in the source.
#pragma warning disable xUnit1051 // The source's bind/connect/write/close calls do not observe the test cancellation.
public class SocketSslSessionReuseTest : AbstractSocketTest
{

    private static new readonly IInternalLogger logger = InternalLoggerFactory.GetInstance(typeof(SocketSslSessionReuseTest));

    private static readonly FileInfo CERT_FILE;
    private static readonly FileInfo KEY_FILE;

    static SocketSslSessionReuseTest()
    {
        X509Bundle cert = new CertificateBuilder()
                .Subject("cn=localhost")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();
        CERT_FILE = cert.ToTempCertChainPem();
        KEY_FILE = cert.ToTempPrivateKeyPem();
    }

    public static IEnumerable<object[]> JdkOnly()
    {
        return new List<object[]>
        {
            new object[]
            {
                SslContextBuilder.ForServer(CERT_FILE, KEY_FILE).SslProvider(SslProvider.JDK),
                SslContextBuilder.ForClient().TrustManager(CERT_FILE).SslProvider(SslProvider.JDK)
                        .EndpointIdentificationAlgorithm(null)
            }
        };
    }

    public static bool IsMacOS
    {
        get
        {
            return OperatingSystem.IsMacOS();
        }
    }

    [Theory(Timeout = 30000, SkipWhen = nameof(IsMacOS),
        Skip = "SslStream on macOS has no TLS 1.2 server session cache or ticket issuance.")]
    [MemberData(nameof(JdkOnly), DisableDiscoveryEnumeration = true)]
    public async Task TestSslSessionReuse(SslContextBuilder serverCtx, SslContextBuilder clientCtx)
    {
        await Run(TestContext.Current, (sb, cb) => TestSslSessionReuse0(sb, cb, serverCtx, clientCtx, expectReuse: true));
    }

    [Theory(Timeout = 30000, SkipUnless = nameof(IsMacOS), Skip = "SecureTransport is specific to macOS.")]
    [MemberData(nameof(JdkOnly), DisableDiscoveryEnumeration = true)]
    public async Task TestMacOSPerformsTwoFullHandshakes(SslContextBuilder serverCtx, SslContextBuilder clientCtx)
    {
        await Run(TestContext.Current, (sb, cb) => TestSslSessionReuse0(sb, cb, serverCtx, clientCtx, expectReuse: false));
    }

    private static async Task TestSslSessionReuse0(ServerBootstrap sb, Bootstrap cb,
                                                   SslContextBuilder serverCtxBldr, SslContextBuilder clientCtxBldr,
                                                   bool expectReuse)
    {
        ReadAndDiscardHandler sh = new ReadAndDiscardHandler(true, true);
        ReadAndDiscardHandler ch = new ReadAndDiscardHandler(false, true);
        string[] protocols = { "TLSv1", "TLSv1.1", "TLSv1.2" };
        SslContext serverCtx = serverCtxBldr.Protocols(protocols).Build();
        SslContext clientCtx = clientCtxBldr.Protocols(protocols).Build();
        // SslStream does not expose the session ID needed to verify TLS 1.2 session reuse.
        ClientSessionContext clientSessionContext = new ClientSessionContext();

        sb.ChildHandler(new ActionChannelInitializer<IChannel>(sch =>
        {
            SslHandler engine = serverCtx.NewHandler(sch.Alloc());

            sch.Pipeline().AddLast(engine);
            sch.Pipeline().AddLast(sh);
        }));
        IChannel sc = await sb.BindAsync();

        cb.Handler(new ActionChannelInitializer<IChannel>(sch =>
        {
            IPEndPoint serverAddr = (IPEndPoint) sc.LocalAddress();
            // NetUtil.LOCALHOST retains "localhost" for InetSocketAddress.getHostString().
            SslHandler engine = clientCtx.NewHandler(sch.Alloc(), "localhost", serverAddr.Port);

            sch.Pipeline().AddLast(clientSessionContext.NewServerHelloRecorder());
            sch.Pipeline().AddLast(engine);
            sch.Pipeline().AddLast(ch);
        }));

        try
        {
            ClientSessionContext clientSessionCtx = clientSessionContext;
            IChannel cc = await cb.ConnectAsync(sc.LocalAddress());
            ByteBuf msg = RandomBufferType(cc.Alloc(), new byte[] { 0xa, 0xb, 0xc, 0xd }, 0, 4);

            await WriteAndFlushAndClose(cc, msg);
            await cc.CloseFuture();
            RethrowHandlerExceptions(sh, ch);
            // SslStream may already have a cached session from an earlier transport permutation.
            int resumed = clientSessionCtx.ResumedHandshakes;
            ISet<string> sessions = SessionIdSet(clientSessionCtx.GetIds());
            Assert.Single(sessions);

            cc = await cb.ConnectAsync(sc.LocalAddress());
            msg = RandomBufferType(cc.Alloc(), new byte[] { 0xa, 0xb, 0xc, 0xd }, 0, 4);
            await WriteAndFlushAndClose(cc, msg);
            await cc.CloseFuture();
            if (expectReuse)
            {
                Assert.Equal(resumed + 1, clientSessionCtx.ResumedHandshakes);
                AssertEquals(sessions, SessionIdSet(clientSessionCtx.GetIds()), "Expected no new sessions");
            }
            else
            {
                Assert.Equal(0, clientSessionCtx.ResumedHandshakes);
                Assert.Equal(2, clientSessionCtx.FullHandshakes);
            }

            RethrowHandlerExceptions(sh, ch);
        }
        finally
        {
            // awaitUninterruptibly() waits without rethrowing a failure, as ConfigureAwaitOptions.SuppressThrowing
            // (as DatagramMulticastSourceTest).
            await sc.CloseAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // CLR: cc.writeAndFlush(msg).addListener(ChannelFutureListener.CLOSE).sync(): the listener closes the channel when
    // the write completes, a continuation as in SocketHalfClosedSourceTest, and sync() awaits the write, rethrowing its
    // failure.
    private static async Task WriteAndFlushAndClose(IChannel cc, ByteBuf msg)
    {
        Task future = cc.WriteAndFlushAsync(msg);
        _ = future.ContinueWith(_ => cc.CloseAsync(), TaskScheduler.Default);
        await future;
    }

    private static void AssertEquals(ISet<string> expected, ISet<string> actual, string message)
    {
        Assert.True(expected.SetEquals(actual), message + " ==> expected: <[" + string.Join(", ", expected) +
                "]> but was: <[" + string.Join(", ", actual) + "]>");
    }

    // SslStream exposes neither a trust callback specific to resumption nor a session object for retaining values.

    private static void RethrowHandlerExceptions(ReadAndDiscardHandler sh, ReadAndDiscardHandler ch)
    {
        if (sh.exception.Get() != null && !(sh.exception.Get() is IOException))
        {
            throw new AggregateException(sh.exception.Get());
        }
        if (ch.exception.Get() != null && !(ch.exception.Get() is IOException))
        {
            throw new AggregateException(ch.exception.Get());
        }
        if (sh.exception.Get() != null)
        {
            throw new AggregateException(sh.exception.Get());
        }
        if (ch.exception.Get() != null)
        {
            throw new AggregateException(ch.exception.Get());
        }
    }

    private static ISet<string> SessionIdSet(IEnumerator<byte[]> sessionIds)
    {
        ISet<string> idSet = new HashSet<string>();
        byte[] id;

        while (sessionIds.MoveNext())
        {
            id = sessionIds.Current;
            idSet.Add(ByteBufUtil.HexDump(Unpooled.WrappedBuffer(id)));
        }

        return idSet;
    }

    [Sharable]
    private class ReadAndDiscardHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        internal readonly AtomicReference<Exception> exception = new AtomicReference<Exception>();
        private readonly bool server;
        private readonly bool autoRead;

        internal ReadAndDiscardHandler(bool server, bool autoRead)
        {
            this.server = server;
            this.autoRead = autoRead;
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf @in)
        {
            @in.SkipBytes(@in.ReadableBytes());
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            try
            {
                ctx.Flush();
            }
            finally
            {
                if (!autoRead)
                {
                    ctx.Read();
                }
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            if (logger.IsWarnEnabled())
            {
                logger.Warn(
                        "Unexpected exception from the " +
                        (server? "server" : "client") + " side", cause);
            }

            exception.CompareAndSet(null, cause);
            _ = ctx.CloseAsync();
        }
    }

    // CLR-only helper standing in for the client's SSLSessionContext (see TestSslSessionReuse0): it keeps the session ids
    // of the ServerHello messages that its recorders read.
    private sealed class ClientSessionContext
    {
        private readonly ConcurrentQueue<byte[]> ids = new ConcurrentQueue<byte[]>();

        internal int FullHandshakes { get; private set; }

        internal int ResumedHandshakes { get; private set; }

        internal IEnumerator<byte[]> GetIds()
        {
            return ids.GetEnumerator();
        }

        internal IChannelHandler NewServerHelloRecorder()
        {
            return new ServerHelloRecorder(this);
        }

        // Reads the first inbound bytes of a client channel without consuming them: the ServerHello is the first
        // handshake message of the server ("TLSPlaintext" record header of 5 bytes, then "HandshakeType msg_type;
        // uint24 length;", then "ProtocolVersion server_version; Random random; SessionID session_id;" with a 32-byte
        // Random and "opaque SessionID<0..32>", RFC 5246 6.2.1, 7.4 and 7.4.1.3).
        private sealed class ServerHelloRecorder : ChannelInboundHandlerAdapter
        {
            private const byte HANDSHAKE = 22;
            private const byte SERVER_HELLO = 2;
            private const int SESSION_ID_LENGTH_OFFSET = 5 + 4 + 2 + 32;

            private readonly ClientSessionContext sessionContext;
            private ByteBuf cumulation = Unpooled.Buffer();

            internal ServerHelloRecorder(ClientSessionContext sessionContext)
            {
                this.sessionContext = sessionContext;
            }

            public override void ChannelRead(IChannelHandlerContext ctx, object msg)
            {
                if (cumulation != null && msg is ByteBuf buf)
                {
                    cumulation.WriteBytes(buf, buf.ReaderIndex(), buf.ReadableBytes());
                    Record();
                }

                ctx.FireChannelRead(msg);
            }

            public override void HandlerRemoved(IChannelHandlerContext ctx)
            {
                Release();
            }

            private void Record()
            {
                if (cumulation.ReadableBytes() <= SESSION_ID_LENGTH_OFFSET)
                {
                    return;
                }

                Assert.Equal(HANDSHAKE, cumulation.GetByte(0));
                Assert.Equal(SERVER_HELLO, cumulation.GetByte(5));

                // TLS 1.2 tickets can have an empty initial session ID. A full handshake
                // sends Certificate after ServerHello, a resumed one goes to ChangeCipherSpec
                // (possibly via NewSessionTicket) without a new certificate.
                int next = 9 + cumulation.GetUnsignedMedium(6);
                int recordEnd = 5 + cumulation.GetUnsignedShort(3);
                if (cumulation.ReadableBytes() <= next)
                {
                    return;
                }

                const byte changeCipherSpec = 20;
                const byte newSessionTicket = 4;
                const byte certificate = 11;
                bool abbreviated = next == recordEnd && cumulation.GetByte(next) == changeCipherSpec;

                if (!abbreviated && next == recordEnd)
                {
                    Assert.Equal(HANDSHAKE, cumulation.GetByte(next));
                    next += 5;
                    if (cumulation.ReadableBytes() <= next)
                    {
                        return;
                    }
                }

                int length = cumulation.GetByte(SESSION_ID_LENGTH_OFFSET);
                byte[] id = new byte[length];
                cumulation.GetBytes(SESSION_ID_LENGTH_OFFSET + 1, id);

                bool resumed = abbreviated || cumulation.GetByte(next) == newSessionTicket;
                if (resumed)
                {
                    sessionContext.ResumedHandshakes++;
                }
                else
                {
                    Assert.Equal(certificate, cumulation.GetByte(next));
                    sessionContext.FullHandshakes++;
                }

                // An abbreviated handshake echoing a client ID for a ticket adds no server session.
                if (!resumed || !sessionContext.ids.TryPeek(out byte[] previous) || previous.Length != 0)
                {
                    sessionContext.ids.Enqueue(id);
                }

                Release();
            }

            private void Release()
            {
                if (cumulation != null)
                {
                    cumulation.Release();
                    cumulation = null;
                }
            }
        }
    }
}
#pragma warning restore xUnit1051
#pragma warning restore xUnit1069
