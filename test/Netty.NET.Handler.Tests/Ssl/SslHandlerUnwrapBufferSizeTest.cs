/*
 * Copyright 2026 The Netty Project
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

using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl;
using Netty.NET.PkiTesting;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Tests.Ssl;

public class SslHandlerUnwrapBufferSizeTest
{
    private const int MaxPlaintextLength = 16 * 1024;
    private const int Records = 5;

    [Theory]
    [InlineData(SslProtocols.TLS_v1_2)]
    [InlineData(SslProtocols.TLS_v1_3)]
    public void TestFullRecordsAreUnwrappedIntoBuffersSizedForThePlaintext(string protocol)
    {
        if (protocol == SslProtocols.TLS_v1_3)
        {
            Assert.SkipUnless(SslProvider.IsTlsv13Supported(SslProvider.JDK), "TLSv1.3 is not supported");
        }

        X509Bundle cert = new CertificateBuilder()
                .Rsa2048()
                .Subject("CN=localhost")
                .SetIsCertificateAuthority(true)
                .BuildSelfSigned();
        SslContext serverContext = SslContextBuilder
                .ForServer((AsymmetricAlgorithm) cert.GetKeyPair(), cert.GetCertificate())
                .Protocols(protocol)
                .Build();
        SslContext clientContext = SslContextBuilder.ForClient()
                .TrustManager(cert.ToTrustManagerFactory())
                .Protocols(protocol)
                .ServerName("localhost")
                .Build();
        EmbeddedChannel server = new EmbeddedChannel();
        EmbeddedChannel client = new EmbeddedChannel();
        ByteBuf wire = Unpooled.Buffer();

        try
        {
            AllocationRecordingAllocator recording = new AllocationRecordingAllocator();
            server.Config().SetAllocator(recording);
            SslHandler serverHandler = serverContext.NewHandler(server.Alloc());
            SslHandler clientHandler = clientContext.NewHandler(client.Alloc());
            server.Pipeline().AddLast(serverHandler);
            client.Pipeline().AddLast(clientHandler);

            Task serverHandshake = serverHandler.HandshakeTask();
            Task clientHandshake = clientHandler.HandshakeTask();
            for (int i = 0; i < 100 && !(serverHandshake.IsCompleted && clientHandshake.IsCompleted); i++)
            {
                Transfer(client, server);
                Transfer(server, client);
            }

            Assert.True(serverHandshake.IsCompletedSuccessfully, serverHandshake.Exception?.ToString());
            Assert.True(clientHandshake.IsCompletedSuccessfully, clientHandshake.Exception?.ToString());
            recording.Capacities.Clear();

            byte[] data = new byte[Records * MaxPlaintextLength];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte) i;
            }

            Assert.True(client.WriteOutbound(Unpooled.WrappedBuffer(data)));
            for (ByteBuf encrypted = client.ReadOutbound<ByteBuf>(); encrypted != null;
                 encrypted = client.ReadOutbound<ByteBuf>())
            {
                try
                {
                    wire.WriteBytes(encrypted);
                }
                finally
                {
                    encrypted.Release();
                }
            }

            int wireRecords = 0;
            while (wire.IsReadable())
            {
                int recordLength = SslUtils.GetEncryptedPacketLength(wire, wire.ReaderIndex(), false);
                Assert.InRange(recordLength, SslUtils.SSL_RECORD_HEADER_LENGTH, wire.ReadableBytes());
                server.WriteInbound(wire.ReadRetainedSlice(recordLength));
                wireRecords++;
            }

            int received = 0;
            for (ByteBuf plaintext = server.ReadInbound<ByteBuf>(); plaintext != null;
                 plaintext = server.ReadInbound<ByteBuf>())
            {
                try
                {
                    Assert.InRange(plaintext.Capacity(), 1, MaxPlaintextLength);
                    int length = plaintext.ReadableBytes();
                    Assert.InRange(length, 1, data.Length - received);

                    for (int i = 0; i < length; i++)
                    {
                        Assert.Equal(data[received + i], plaintext.GetByte(plaintext.ReaderIndex() + i));
                    }

                    received += length;
                }
                finally
                {
                    plaintext.Release();
                }
            }

            Assert.Equal(data.Length, received);
            Assert.Equal(wireRecords, recording.Capacities.Count);
            Assert.All(recording.Capacities, capacity => Assert.InRange(capacity, 1, MaxPlaintextLength));
        }
        finally
        {
            wire.Release();
            client.FinishAndReleaseAll();
            server.FinishAndReleaseAll();
            ReferenceCountUtil.Release(clientContext);
            ReferenceCountUtil.Release(serverContext);
        }
    }

    private static void Transfer(EmbeddedChannel from, EmbeddedChannel to)
    {
        for (ByteBuf record = from.ReadOutbound<ByteBuf>(); record != null; record = from.ReadOutbound<ByteBuf>())
        {
            to.WriteInbound(record);
        }
    }

    private sealed class AllocationRecordingAllocator : AbstractByteBufAllocator
    {
        internal List<int> Capacities { get; } = new List<int>();

        public override bool IsDirectBufferPooled()
        {
            return false;
        }

        protected override ByteBuf NewHeapBuffer(int initialCapacity, int maxCapacity)
        {
            Capacities.Add(initialCapacity);
            return Unpooled.Buffer(initialCapacity, maxCapacity);
        }

        protected override ByteBuf NewDirectBuffer(int initialCapacity, int maxCapacity)
        {
            Capacities.Add(initialCapacity);
            return Unpooled.DirectBuffer(initialCapacity, maxCapacity);
        }
    }
}
