/*
 * Copyright 2013 The Netty Project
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
using System.Buffers;
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Udt.Nio;

internal abstract class NioUdtConnectorChannel(IChannel parent, TypeUdt type, KindUdt kind, SocketUdt socket)
    : AbstractNioUdtChannel(parent, type, kind, socket)
{
    private const int MaximumMessageSize = 128 * 1024;

    protected override object FilterOutboundMessage(object msg)
    {
        if (TransportType == TypeUdt.Stream ? msg is ByteBuf : msg is UdtMessage)
        {
            return msg;
        }

        throw new NotSupportedException("Incompatible UDT payload.");
    }

    internal override bool HasDoWriteLoop => true;

    protected override void DoWrite(ChannelOutboundBuffer outbound)
    {
        int spins = Config().GetWriteSpinCount();
        while (outbound.Current() is object msg)
        {
            ByteBuf buffer = msg is UdtMessage message ? message.Content() : (ByteBuf)msg;
            int length = buffer.ReadableBytes();
            if (length == 0)
            {
                outbound.Remove();
                continue;
            }

            if (spins-- == 0)
            {
                AddAndSubmit(NioIoOps.WRITE);
                return;
            }

            int written = DoWriteBytes(buffer, length);
            if (written is -1 or 0)
            {
                AddAndSubmit(NioIoOps.WRITE);
                return;
            }

            SocketUdt.Check(written);
            if (TransportType == TypeUdt.Datagram)
            {
                if (written != length)
                {
                    throw new IOException("Incomplete UDT message write.");
                }

                outbound.Remove();
            }
            else
            {
                outbound.RemoveBytes(written);
            }
        }

        RemoveAndSubmit(NioIoOps.WRITE);
    }

    private int DoWriteBytes(ByteBuf buffer, int length)
    {
        byte[] bytes = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            buffer.GetBytes(buffer.ReaderIndex(), bytes.AsSpan(0, length));
            return SocketUdt.Send(Socket, (int)TransportType, bytes, length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    protected override void ReadReady()
    {
        var alloc = RecvBufAllocHandle();
        alloc.Reset(Config());
        do
        {
            ByteBuf buffer = TransportType == TypeUdt.Datagram ? Alloc().DirectBuffer(MaximumMessageSize) :
                    alloc.Allocate(Alloc());
            try
            {
                alloc.AttemptedBytesRead(buffer.WritableBytes());
                int read = DoReadBytes(buffer);
                if (read is -1 or 0)
                {
                    alloc.LastBytesRead(0);
                    break;
                }

                SocketUdt.Check(read);
                if (TransportType == TypeUdt.Datagram && read >= MaximumMessageSize)
                {
                    throw new ChannelException("Invalid config : increase receive buffer size to avoid message truncation");
                }

                alloc.LastBytesRead(read);
                alloc.IncMessagesRead(1);
                object msg = TransportType == TypeUdt.Datagram ? new UdtMessage(buffer) : buffer;
                buffer = null;
                Pipeline().FireChannelRead(msg);
            }
            finally
            {
                buffer?.Release();
            }
        }
        while (IsOpen() && alloc.ContinueReading());

        alloc.ReadComplete();
        Pipeline().FireChannelReadComplete();
    }

    private int DoReadBytes(ByteBuf buffer)
    {
        int length = buffer.WritableBytes();
        byte[] bytes = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int read = SocketUdt.Receive(Socket, (int)TransportType, bytes, length);
            if (read > 0)
            {
                buffer.WriteBytes(bytes.AsSpan(0, read));
            }

            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }
}

internal class NioUdtByteConnectorChannel(IChannel parent = null, SocketUdt socket = null,
        KindUdt kind = KindUdt.Connector) : NioUdtConnectorChannel(parent, TypeUdt.Stream, kind, socket);

internal sealed class NioUdtByteRendezvousChannel() : NioUdtByteConnectorChannel(kind: KindUdt.Rendezvous);

internal class NioUdtMessageConnectorChannel(IChannel parent = null, SocketUdt socket = null,
        KindUdt kind = KindUdt.Connector) : NioUdtConnectorChannel(parent, TypeUdt.Datagram, kind, socket);

internal sealed class NioUdtMessageRendezvousChannel() : NioUdtMessageConnectorChannel(kind: KindUdt.Rendezvous);
