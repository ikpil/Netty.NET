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

using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Udt.Nio;

internal enum TypeUdt
{
    Stream,
    Datagram
}

internal enum KindUdt
{
    Acceptor,
    Connector,
    Rendezvous
}

internal interface IUdtChannel : IChannel
{
    SocketUdt Socket { get; }
}

internal interface IUdtServerChannel : IUdtChannel, IServerChannel
{
}

internal sealed class UdtMessage(ByteBuf data) : DefaultByteBufHolder(data)
{
    public override UdtMessage Replace(ByteBuf content)
    {
        return new UdtMessage(content);
    }
}

internal sealed class NioUdtProvider(TypeUdt type, KindUdt kind)
{
    internal static readonly NioUdtProvider BYTE_ACCEPTOR = new(TypeUdt.Stream, KindUdt.Acceptor);
    internal static readonly NioUdtProvider BYTE_CONNECTOR = new(TypeUdt.Stream, KindUdt.Connector);
    internal static readonly NioUdtProvider BYTE_RENDEZVOUS = new(TypeUdt.Stream, KindUdt.Rendezvous);
    internal static readonly NioUdtProvider MESSAGE_ACCEPTOR = new(TypeUdt.Datagram, KindUdt.Acceptor);
    internal static readonly NioUdtProvider MESSAGE_CONNECTOR = new(TypeUdt.Datagram, KindUdt.Connector);
    internal static readonly NioUdtProvider MESSAGE_RENDEZVOUS = new(TypeUdt.Datagram, KindUdt.Rendezvous);
    internal static readonly IIoHandlerFactory BYTE_PROVIDER = new NioUdtIoHandler.Factory(TypeUdt.Stream);
    internal static readonly IIoHandlerFactory MESSAGE_PROVIDER = new NioUdtIoHandler.Factory(TypeUdt.Datagram);

    internal static SocketUdt ChannelUdt(IChannel channel)
    {
        return (channel as IUdtChannel)?.Socket;
    }

    internal KindUdt Kind()
    {
        return kind;
    }

    internal TypeUdt Type()
    {
        return type;
    }

    internal IUdtChannel NewChannel()
    {
        return (kind, type) switch
        {
            (KindUdt.Acceptor, TypeUdt.Stream) => new NioUdtByteAcceptorChannel(),
            (KindUdt.Acceptor, TypeUdt.Datagram) => new NioUdtMessageAcceptorChannel(),
            (KindUdt.Connector, TypeUdt.Stream) => new NioUdtByteConnectorChannel(),
            (KindUdt.Connector, TypeUdt.Datagram) => new NioUdtMessageConnectorChannel(),
            (KindUdt.Rendezvous, TypeUdt.Stream) => new NioUdtByteRendezvousChannel(),
            (KindUdt.Rendezvous, TypeUdt.Datagram) => new NioUdtMessageRendezvousChannel(),
            _ => throw new ChannelException("Unknown UDT channel kind or type.")
        };
    }
}
