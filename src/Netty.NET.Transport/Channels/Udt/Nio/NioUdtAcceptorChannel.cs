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
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Netty.NET.Transport.Channels.Udt.Nio;

internal abstract class NioUdtAcceptorChannel(TypeUdt type)
    : AbstractNioUdtChannel(null, type, KindUdt.Acceptor), IUdtServerChannel
{
    protected override EndPoint RemoteAddress0()
    {
        return null;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        base.DoBindAsync(address, cancellationToken).GetAwaiter().GetResult();
        SocketUdt.Check(SocketUdt.Listen(Socket, 64));
        return Task.CompletedTask;
    }

    protected override Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }

    protected override object FilterOutboundMessage(object msg)
    {
        throw new NotSupportedException();
    }

    protected override void ReadReady()
    {
        SocketUdt socket = Socket.Accept();
        if (socket != null)
        {
            Pipeline().FireChannelRead(NewConnectorChannel(socket));
        }

        Pipeline().FireChannelReadComplete();
    }

    protected abstract IUdtChannel NewConnectorChannel(SocketUdt socket);
}

internal sealed class NioUdtByteAcceptorChannel() : NioUdtAcceptorChannel(TypeUdt.Stream)
{
    protected override IUdtChannel NewConnectorChannel(SocketUdt socket)
    {
        return new NioUdtByteConnectorChannel(this, socket);
    }
}

internal sealed class NioUdtMessageAcceptorChannel() : NioUdtAcceptorChannel(TypeUdt.Datagram)
{
    protected override IUdtChannel NewConnectorChannel(SocketUdt socket)
    {
        return new NioUdtMessageConnectorChannel(this, socket);
    }
}
