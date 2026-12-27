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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Sctp.Nio;

internal sealed class NioSctpChannel : AbstractNioMessageChannel
{
    public NioSctpChannel() : this(null, LinuxSctp.Open())
    {
    }

    internal NioSctpChannel(IChannel parent, Socket socket) : base(parent, socket, NioIoOps.READ, new ChannelMetadata(false))
    {
        try
        {
            LinuxSctp.EnableDataIo(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal Association Association()
    {
        if (!JavaChannel().Connected)
        {
            return null;
        }

        try
        {
            return LinuxSctp.Association(JavaChannel());
        }
        catch (SocketException)
        {
            return null;
        }
    }

    public override bool IsActive()
    {
        return IsOpen() && Association() != null;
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
        return Normalize(JavaChannel().RemoteEndPoint);
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JavaChannel().Bind(address);
        return Task.CompletedTask;
    }

    protected override bool DoConnect(EndPoint remoteAddress, EndPoint localAddress)
    {
        if (localAddress != null)
        {
            JavaChannel().Bind(localAddress);
        }

        bool success = false;
        try
        {
            try
            {
                JavaChannel().Connect(remoteAddress);
            }
            catch (SocketException cause) when (cause.SocketErrorCode is SocketError.WouldBlock or SocketError.InProgress)
            {
                AddAndSubmit(NioIoOps.CONNECT);
                success = true;
                return false;
            }

            success = true;
            return true;
        }
        finally
        {
            if (!success)
            {
                DoClose();
            }
        }
    }

    protected override void DoFinishConnect()
    {
        int error = (int)JavaChannel().GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error);
        if (error != 0)
        {
            throw new SocketException(error);
        }

        if (!JavaChannel().Connected)
        {
            throw new NotSupportedException("finishConnect is not supported for " + GetType().FullName);
        }
    }

    protected override int DoReadMessages(List<object> buf)
    {
        var alloc = RecvBufAllocHandle();
        ByteBuf buffer = alloc.Allocate(Alloc());
        bool free = true;
        try
        {
            int received = LinuxSctp.Receive(JavaChannel(), buffer, out var info);
            if (received <= 0)
            {
                return received;
            }

            alloc.LastBytesRead(received);
            buf.Add(new SctpMessage(info, buffer));
            free = false;
            return 1;
        }
        finally
        {
            if (free)
            {
                buffer.Release();
            }
        }
    }

    protected override object FilterOutboundMessage(object msg)
    {
        return msg is SctpMessage ? msg : throw new NotSupportedException("Expected an SctpMessage.");
    }

    protected override bool DoWriteMessage(object msg, ChannelOutboundBuffer outbound)
    {
        var packet = (SctpMessage)msg;
        return !packet.Content().IsReadable() || LinuxSctp.Send(JavaChannel(), packet) > 0;
    }
}
