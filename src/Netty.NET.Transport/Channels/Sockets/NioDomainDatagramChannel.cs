/*
 * Copyright 2021 The Netty Project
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
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Sockets;

public sealed class NioDomainDatagramChannel : AbstractNioMessageChannel, IDomainDatagramChannel
{
    private static readonly ChannelMetadata METADATA = new ChannelMetadata(true, 16);
    private static readonly UnixDomainSocketEndPoint UnnamedSender = new UnixDomainSocketEndPoint("\0");
    private volatile UnixDomainSocketEndPoint _local;
    private volatile UnixDomainSocketEndPoint _remote;

    public NioDomainDatagramChannel()
        : base(null, new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified), NioIoOps.READ, METADATA)
    {
    }

    protected override IChannelConfig NewConfig()
    {
        return new DomainDatagramChannelConfig(this);
    }

    public override bool IsActive()
    {
        return IsOpen() && (((DomainDatagramChannelConfig)Config()).ActiveOnOpen && IsRegistered()
            || _local != null || IsConnected());
    }

    public bool IsConnected()
    {
        return _remote != null;
    }

    protected override EndPoint LocalAddress0()
    {
        return _local;
    }

    protected override EndPoint RemoteAddress0()
    {
        return _remote;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var local = (UnixDomainSocketEndPoint)address;
        JavaChannel().Bind(local);
        _local = local;
        return Task.CompletedTask;
    }

    protected override bool DoConnect(EndPoint remoteAddress, EndPoint localAddress)
    {
        if (IsConnected())
        {
            throw new SocketException((int)SocketError.IsConnected);
        }

        var remote = (UnixDomainSocketEndPoint)remoteAddress;

        if (localAddress != null)
        {
            JavaChannel().Bind((UnixDomainSocketEndPoint)localAddress);
        }

        bool success = false;

        try
        {
            JavaChannel().Connect(remote);
            success = true;
        }
        catch (SocketException e) when (IsMissingPath(e, remote))
        {
            throw new FileNotFoundException(e.Message, remote.ToString(), e);
        }
        finally
        {
            if (!success)
            {
                DoClose();
            }
        }

        if (localAddress != null)
        {
            _local = (UnixDomainSocketEndPoint)localAddress;
        }

        _remote = remote;
        return true;
    }

    // System.Net.Sockets maps ENOENT to AddressNotAvailable for Unix datagram destinations.
    private static bool IsMissingPath(SocketException error, UnixDomainSocketEndPoint remote)
    {
        // A leading NUL in sun_path denotes an abstract address, not a filesystem path.
        const int SunPathOffset = 2;
        return error.SocketErrorCode == SocketError.AddressNotAvailable && remote != null
            && remote.Serialize()[SunPathOffset] != 0 && !Path.Exists(remote.ToString());
    }

    protected override void DoFinishConnect()
    {
        throw new InvalidOperationException();
    }

    protected override Task DoDisconnectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DoClose();
        return Task.CompletedTask;
    }

    protected override void DoClose()
    {
        base.DoClose();
        JavaChannel().Dispose();
        _local = null;
        _remote = null;
    }

    protected override bool ContinueOnWriteError()
    {
        // A datagram channel can write to multiple remote peers.
        return true;
    }

    protected override object FilterOutboundMessage(object msg)
    {
        if (msg is ByteBuf || msg is IAddressedEnvelope<ByteBuf, EndPoint> envelope
            && envelope.Recipient() is null or UnixDomainSocketEndPoint)
        {
            return msg;
        }

        throw new NotSupportedException("Expected a ByteBuf or a Unix domain datagram envelope.");
    }

    protected override bool DoWriteMessage(object msg, ChannelOutboundBuffer @in)
    {
        if (@in.IsCurrentCancelled)
        {
            return true;
        }

        var envelope = msg as IAddressedEnvelope<ByteBuf, EndPoint>;
        ByteBuf data = envelope == null ? (ByteBuf)msg : envelope.Content();
        var recipient = (UnixDomainSocketEndPoint)envelope?.Recipient();

        try
        {
            return NioDatagramChannel.SendDatagram(JavaChannel(), data.ReadableSequence, recipient) >= 0;
        }
        catch (SocketException e) when (IsMissingPath(e, recipient))
        {
            throw new FileNotFoundException(e.Message, recipient.ToString(), e);
        }
    }

    protected override int DoReadMessages(List<object> buf)
    {
        var handle = RecvBufAllocHandle();
        ByteBuf data = handle.Allocate(Config().GetAllocator());

        try
        {
            handle.AttemptedBytesRead(data.WritableBytes());
            Span<byte> memory = data.AsMemory(data.WriterIndex(), data.WritableBytes()).Span;
            EndPoint sender = _remote;
            int received;

            if (sender != null)
            {
                received = JavaChannel().Receive(memory, SocketFlags.None);
                handle.LastBytesRead(received);
                if (received <= 0)
                {
                    return 0;
                }
            }
            else
            {
                sender = UnnamedSender;
                received = JavaChannel().ReceiveFrom(memory, SocketFlags.None, ref sender);
                // A zero-sized datagram must not stop the read loop.
                handle.LastBytesRead(Math.Max(1, received));
            }

            data.WriterIndex(data.WriterIndex() + received);
            buf.Add(new DomainDatagramPacket(data, _local, (UnixDomainSocketEndPoint)sender));
            data = null;
            return 1;
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock)
        {
            handle.LastBytesRead(-1);
            return 0;
        }
        finally
        {
            data?.Release();
        }
    }

    protected override bool ContinueReading(IRecvByteBufAllocator.IHandle handle)
    {
        return handle is IRecvByteBufAllocator.IExtendedHandle extended
            ? extended.ContinueReading(static () => true) : handle.ContinueReading();
    }

    private sealed class DomainDatagramChannelConfig : DefaultChannelConfig
    {
        private readonly Socket _socket;
        internal volatile bool ActiveOnOpen;

        internal DomainDatagramChannelConfig(NioDomainDatagramChannel channel)
            : base(channel, new FixedRecvByteBufAllocator(2048))
        {
            _socket = channel.JavaChannel();
        }

#pragma warning disable CS0618
        public override IReadOnlyDictionary<ChannelOption, object> GetOptions()
        {
            return new Dictionary<ChannelOption, object>(base.GetOptions())
            {
                [ChannelOption.SO_SNDBUF] = _socket.SendBufferSize,
                [ChannelOption.DATAGRAM_CHANNEL_ACTIVE_ON_REGISTRATION] = ActiveOnOpen
            };
        }

        protected override bool TryGetValue(ChannelOption option, out object value)
        {
            if (option == ChannelOption.SO_SNDBUF)
            {
                value = _socket.SendBufferSize;
                return true;
            }

            if (option == ChannelOption.DATAGRAM_CHANNEL_ACTIVE_ON_REGISTRATION)
            {
                value = ActiveOnOpen;
                return true;
            }

            return base.TryGetValue(option, out value);
        }

        protected override bool SetValue(ChannelOption option, object value)
        {
            if (option == ChannelOption.SO_SNDBUF)
            {
                _socket.SendBufferSize = (int)value;
                return true;
            }

            if (option == ChannelOption.DATAGRAM_CHANNEL_ACTIVE_ON_REGISTRATION)
            {
                if (Channel.IsRegistered())
                {
                    throw new InvalidOperationException("Can only change before channel registration");
                }

                ActiveOnOpen = (bool)value;
                return true;
            }

            return base.SetValue(option, value);
        }
#pragma warning restore CS0618

        protected override void AutoReadCleared()
        {
            ((AbstractChannel)Channel).ClearReadPending();
        }
    }
}
