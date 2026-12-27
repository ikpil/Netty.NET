/*
 * Copyright 2024 The Netty Project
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
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Sockets;

/**
 * {@link DuplexChannel} which uses NIO selector based implementation to support
 * UNIX Domain Sockets. This is only supported when using Java 16+.
 */
/// <summary>A stream channel for Unix domain sockets provided by the CLR.</summary>
public sealed class NioDomainSocketChannel : AbstractNioByteChannel, IDuplexChannel
{
    /// <summary>The channel owns this handle. Keep it open until the descriptor write completes.</summary>
    public SafeSocketHandle Fd()
    {
        return JavaChannel().SafeHandle;
    }

    /**
     * Create a new instance
     */
    public NioDomainSocketChannel() : this(new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
    {
    }

    /**
     * Create a new instance using the given {@link SocketChannel}.
     */
    public NioDomainSocketChannel(Socket socket) : this(null, socket)
    {
    }

    /**
     * Create a new instance
     *
     * @param parent    the {@link Channel} which created this instance or {@code null} if it was created by the user
     * @param socket    the {@link SocketChannel} which will be used
     */
    public NioDomainSocketChannel(IChannel parent, Socket socket) : base(parent, Validate(socket))
    {
    }

    /// <summary>Returns kernel credentials for the Unix domain socket peer.
    /// On macOS a socket without a peer reports PID 0, UID -1 and no groups.</summary>
    public PeerCredentials PeerCredentials()
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxSocketOptions.GetPeerCredentials(JavaChannel());
        }

        if (OperatingSystem.IsMacOS())
        {
            return UnixSocketOptions.GetPeerCredentials(JavaChannel());
        }

        throw new PlatformNotSupportedException("Peer credentials require Linux or macOS.");
    }

    protected override EndPoint LocalAddress0()
    {
        try
        {
            return JavaChannel().LocalEndPoint;
        }
        catch (Exception)
        {
            // ignore
        }

        return null;
    }

    protected override EndPoint RemoteAddress0()
    {
        try
        {
            return JavaChannel().RemoteEndPoint;
        }
        catch (Exception)
        {
            // ignore
        }

        return null;
    }

    protected override object FilterOutboundMessage(object msg)
    {
        if (UnixDomainSocket.SupportsFileDescriptors && msg is SafeSocketHandle or SafeFileHandle)
        {
            return msg;
        }

        return base.FilterOutboundMessage(msg);
    }

    protected override void DoWrite(ChannelOutboundBuffer @in)
    {
        int writeSpinCount = Config().GetWriteSpinCount();

        do
        {
            if (@in.IsEmpty())
            {
                // All written so clear OP_WRITE
                ClearOpWrite();
                // Directly return here so incompleteWrite(...) is not called.
                return;
            }

            if (@in.Current() is SafeHandle descriptor)
            {
                if (!UnixDomainSocket.SendFd(Fd(), descriptor))
                {
                    IncompleteWrite(true);
                    return;
                }

                @in.Remove();
                writeSpinCount--;
                continue;
            }

            // Ensure the pending writes are made of ByteBufs only.
            int maxBytesPerGatheringWrite = GetMaxBytesPerGatheringWrite();
            ReadOnlyMemory<byte>[] nioBuffers = @in.NioBuffers(1024, maxBytesPerGatheringWrite);
            int nioBufferCnt = @in.NioBufferCount();

            // Always use nioBuffers() to workaround data-corruption.
            // See https://github.com/netty/netty/issues/2761
            switch (nioBufferCnt)
            {
                case 0:
                    // We have something else beside ByteBuffers to write so fallback to normal writes.
                    writeSpinCount -= DoWrite0(@in);
                    break;
                case 1:
                {
                    // Only one ByteBuf so use non-gathering write
                    // Zero length buffers are not added to nioBuffers by ChannelOutboundBuffer, so there is no need
                    // to check if the total size of all the buffers is non-zero.
                    ReadOnlyMemory<byte> buffer = nioBuffers[0];
                    int attemptedBytes = buffer.Length;
                    int localWrittenBytes = WriteSocket(buffer);
                    if (localWrittenBytes <= 0)
                    {
                        IncompleteWrite(true);
                        return;
                    }

                    AdjustMaxBytesPerGatheringWrite(attemptedBytes, localWrittenBytes, maxBytesPerGatheringWrite);
                    @in.RemoveBytes(localWrittenBytes);
                    --writeSpinCount;
                    break;
                }
                default:
                {
                    // Zero length buffers are not added to nioBuffers by ChannelOutboundBuffer, so there is no need
                    // to check if the total size of all the buffers is non-zero.
                    // We limit the max amount to int above so cast is safe
                    long attemptedBytes = @in.NioBufferSize();
                    long localWrittenBytes = WriteSocket(nioBuffers, 0, nioBufferCnt);
                    if (localWrittenBytes <= 0)
                    {
                        IncompleteWrite(true);
                        return;
                    }

                    // Casting to int is safe because we limit the total amount of data in the nioBuffers to int above.
                    AdjustMaxBytesPerGatheringWrite((int)attemptedBytes, (int)localWrittenBytes,
                            maxBytesPerGatheringWrite);
                    @in.RemoveBytes(localWrittenBytes);
                    --writeSpinCount;
                    break;
                }
            }
        } while (writeSpinCount > 0);

        IncompleteWrite(writeSpinCount < 0);
    }

    protected override AbstractNioUnsafe NewUnsafe()
    {
        return new NioSocketChannelUnsafe(this);
    }

    private sealed class NioSocketChannelUnsafe : NioByteUnsafe
    {
        private readonly NioDomainSocketChannel _channel;

        internal NioSocketChannelUnsafe(NioDomainSocketChannel channel) : base(channel)
        {
            _channel = channel;
        }

        public override void Read()
        {
            var config = (DefaultSocketChannelConfig)_channel.Config();
            if (config.GetReadMode() == DomainSocketReadMode.BYTES)
            {
                base.Read();
                return;
            }

            ReadFd(config);
        }

        private void ReadFd(DefaultSocketChannelConfig config)
        {
            if (_channel.IsInputShutdown())
            {
                _channel.ClearReadPending();
                return;
            }

            IChannelPipeline pipeline = _channel.Pipeline();
            var handle = _channel.RecvBufAllocHandle();
            handle.Reset(config);

            try
            {
                do
                {
                    int result = UnixDomainSocket.RecvFd(_channel.Fd(), out SafeFileHandle descriptor);
                    // KQueue counts one descriptor. Epoll records the descriptor number.
                    handle.LastBytesRead(OperatingSystem.IsMacOS() && result > 0 ? 1 : result);

                    if (result == 0)
                    {
                        break;
                    }

                    if (result == -1)
                    {
                        Close();
                        return;
                    }

                    handle.IncMessagesRead(1);
                    _channel.ReadPending = false;
                    pipeline.FireChannelRead(descriptor);
                } while (config.GetReadMode() == DomainSocketReadMode.FILE_DESCRIPTORS && handle.ContinueReading());

                handle.ReadComplete();
                pipeline.FireChannelReadComplete();
            }
            catch (Exception cause)
            {
                handle.ReadComplete();
                pipeline.FireChannelReadComplete();
                pipeline.FireExceptionCaught(cause);
            }
            finally
            {
                if (!_channel.ReadPending && !config.IsAutoRead())
                {
                    RemoveReadOp();
                }
            }
        }
    }

    private static Socket Validate(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (socket.AddressFamily != AddressFamily.Unix || socket.SocketType != SocketType.Stream)
        {
            throw new ArgumentException("A Unix domain stream socket is required.", nameof(socket));
        }

        return socket;
    }
}
