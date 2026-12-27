/*
 * Copyright 2011 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Sctp.Nio;

internal sealed class NioSctpServerChannel : AbstractNioMessageChannel, IServerChannel
{
    public NioSctpServerChannel() : base(null, LinuxSctp.Open(), NioIoOps.ACCEPT, new ChannelMetadata(false, 16))
    {
    }

    public override bool IsActive()
    {
        return IsOpen() && LocalAddress0() != null;
    }

    protected override IChannelConfig NewConfig()
    {
        return new DefaultSctpChannelConfig(this, JavaChannel());
    }

    protected override EndPoint LocalAddress0()
    {
        return LinuxSctp.LocalAddress(JavaChannel());
    }

    protected override void DoClose()
    {
        base.DoClose();
        JavaChannel().Dispose();
    }

    protected override EndPoint RemoteAddress0()
    {
        return null;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JavaChannel().Bind(address);
        JavaChannel().Listen(((DefaultSctpChannelConfig)Config()).Backlog);
        return Task.CompletedTask;
    }

    protected override int DoReadMessages(List<object> buf)
    {
        Socket child = NioServerSocketChannel.Accept(JavaChannel());
        if (child == null)
        {
            return 0;
        }

        try
        {
            buf.Add(new NioSctpChannel(this, child));
            return 1;
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    protected override bool DoConnect(EndPoint remoteAddress, EndPoint localAddress)
    {
        throw new NotSupportedException();
    }

    protected override void DoFinishConnect()
    {
        throw new NotSupportedException();
    }

    protected override object FilterOutboundMessage(object msg)
    {
        throw new NotSupportedException();
    }

    protected override bool DoWriteMessage(object msg, ChannelOutboundBuffer outbound)
    {
        throw new NotSupportedException();
    }
}
