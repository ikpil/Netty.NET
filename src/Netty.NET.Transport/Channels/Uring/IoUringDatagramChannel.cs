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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringDatagramChannel : AbstractIoUringChannel, ChannelOutboundBuffer.IMessageProcessor
{
    private readonly PreferredDirectByteBufAllocator _directAllocator = new();
    private readonly MsgHdrMemoryArray _recvmsgHdrs = new(256);
    private readonly MsgHdrMemoryArray _sendmsgHdrs = new(256);
    private readonly int[] _sendmsgResArray = new int[256];
    private ByteBuf _readBuffer;
    private IReferenceCounted[] _retainedWriteBuffers;
    private int _outstandingReads;
    private int _outstandingWrites;
    private bool _inWriteComplete;
    private long _pollOutId;

    internal IoUringDatagramChannel(SocketProtocolFamily family) : base(null, NewSocket(family), false)
    {
    }

    private static Socket NewSocket(SocketProtocolFamily family)
    {
        IoUring.EnsureAvailability();
        return NioSocketChannel.NewIpChannel(family.ToJdkFamily(), SocketType.Dgram, ProtocolType.Udp);
    }

    protected override IChannelConfig NewConfig()
    {
        return new IoUringDatagramChannelConfig(this, Socket);
    }

    public override bool IsActive()
    {
        return IsOpen() && (((IoUringDatagramChannelConfig)Config()).GetActiveOnOpen() && IsRegistered() ||
                base.IsActive());
    }

    public bool IsConnected()
    {
        return Socket.Connected;
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Socket.Bind(address);
        SetActive(true);
        return Task.CompletedTask;
    }

    protected override Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (local != null)
        {
            Socket.Bind(local);
        }

        Socket.Connect(remote);
        SetActive(true);
        return Task.CompletedTask;
    }

    protected override byte ReadOp => Native.IORING_OP_RECVMSG;
    protected override bool WritePending => _outstandingWrites != 0 || _pollOutId != 0;

    protected override bool IsPollInFirst()
    {
        return false;
    }

    protected override bool SocketIsEmpty(int flags)
    {
        return IoUring.IsCqeFSockNonEmptySupported() && (flags & Native.IORING_CQE_F_SOCK_NONEMPTY) == 0;
    }

    protected override long ScheduleRead0(bool first, bool socketIsEmpty)
    {
        int remaining = Registration.Attachment<IoUringIoHandler>().SubmitIfFullAndGetRemaining();
        var alloc = RecvBufAllocHandle();
        _directAllocator.UpdateAllocator(Alloc());
        _readBuffer = alloc.Allocate(_directAllocator);
        try
        {
            int writable = _readBuffer.WritableBytes();
            alloc.AttemptedBytesRead(writable);
            int size = ((IoUringDatagramChannelConfig)Config()).GetMaxDatagramPayloadSize();
            int count = size == 0 ? 1 : Math.Max(1, writable / size);
            count = Math.Min(Math.Min(remaining, _recvmsgHdrs.Capacity()), count);
            ScheduleRecvmsg(_readBuffer, count, size);
            return _outstandingReads == 0 ? 0 : _recvmsgHdrs.Id(0);
        }
        finally
        {
            if (_outstandingReads == 0)
            {
                _readBuffer.Release();
                _readBuffer = null;
            }
        }
    }

    private void ScheduleRecvmsg(ByteBuf buffer, int count, int size)
    {
        nint address = IoUring.MemoryAddress(buffer) + buffer.WriterIndex();
        if (count <= 1)
        {
            ScheduleRecvmsg0(address, buffer.WritableBytes(), true, false);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (!ScheduleRecvmsg0(address, size, i == 0, i + 1 < count))
            {
                break;
            }

            address += size;
        }
    }

    private bool ScheduleRecvmsg0(nint address, int length, bool first, bool more)
    {
        MsgHdrMemory hdr = _recvmsgHdrs.NextHdr();
        if (hdr == null)
        {
            return false;
        }

        hdr.Set(Socket, null, address, length, 0);
        byte flags = more ? Native.IOSQE_HARDLINK : (byte)0;
        int msgFlags = first ? 0 : Native.MSG_DONTWAIT;
        long id = Registration.Submit(IoUringIoOps.NewRecvmsg(Fd(), flags, msgFlags, hdr.Address(), hdr.Idx()));
        if (id == 0)
        {
            _recvmsgHdrs.RestoreNextHdr(hdr);
            return false;
        }

        _recvmsgHdrs.SetId(hdr.Idx(), id);
        _outstandingReads++;
        return true;
    }

    protected override bool HasMoreReads()
    {
        return _outstandingReads > 1;
    }

    protected override void ReadComplete0(int result, int flags, short data, bool rearm)
    {
        var alloc = RecvBufAllocHandle();
        MsgHdrMemory hdr = _recvmsgHdrs.Hdr(data);
        _recvmsgHdrs.SetId(data, MsgHdrMemoryArray.NO_ID);
        _outstandingReads--;
        try
        {
            if (result >= 0)
            {
                alloc.LastBytesRead(result);
                if (hdr.HasPort())
                {
                    alloc.IncMessagesRead(1);
                    Pipeline().FireChannelRead(hdr.Get(Socket, (IPEndPoint)LocalAddress(), _readBuffer, result));
                }
            }
            else if (result == Native.ERRNO_EAGAIN_NEGATIVE)
            {
                alloc.LastBytesRead(0);
            }
            else if (result != Native.ERRNO_ECANCELED_NEGATIVE)
            {
                throw IoError("recvmsg", result);
            }
        }
        catch (Exception cause)
        {
            Pipeline().FireExceptionCaught(cause);
        }

        if (!rearm)
        {
            return;
        }

        _readBuffer.Release();
        _readBuffer = null;
        _recvmsgHdrs.Clear();
        if (result != Native.ERRNO_ECANCELED_NEGATIVE)
        {
            if (alloc.LastBytesRead() > 0 && ContinueReading() && !SocketIsEmpty(flags))
            {
                ScheduleRead(false);
            }
            else
            {
                FinishRead();
            }
        }
    }

    protected override object FilterOutboundMessage(object msg)
    {
        var envelope = msg as IAddressedEnvelope<ByteBuf, IPEndPoint>;
        ByteBuf buffer = envelope?.Content() ?? msg as ByteBuf;
        if (buffer == null)
        {
            throw new NotSupportedException("Expected a DatagramPacket, ByteBuf or addressed ByteBuf.");
        }

        int length = buffer.ReadableBytes();
        if (length == 0 || buffer.TryGetReadOnlyMemory(buffer.ReaderIndex(), length, out var memory) &&
            BufferMemoryLease.TryGetAddress(memory, out _))
        {
            return msg;
        }

        ByteBuf direct = Alloc().DirectBuffer(length);
        try
        {
            direct.WriteBytes(buffer, buffer.ReaderIndex(), length);
            object message = envelope switch
            {
                DatagramPacket packet => packet.Replace(direct),
                null => direct,
                _ => new DefaultAddressedEnvelope<ByteBuf, IPEndPoint>(direct, envelope.Recipient())
            };

            ReferenceCountUtil.Release(msg);
            return message;
        }
        catch
        {
            direct.Release();
            throw;
        }
    }

    internal override bool HasDoWriteLoop => true;

    protected override void DoWrite(ChannelOutboundBuffer outbound)
    {
        if (!WritePending && !_inWriteComplete && !Closing && Registration != null)
        {
            outbound.ForEachFlushedMessage(this);
        }
    }

    bool ChannelOutboundBuffer.IMessageProcessor.ProcessMessage(object msg)
    {
        var packet = msg as IAddressedEnvelope<ByteBuf, IPEndPoint>;
        var buffer = packet?.Content() ?? (ByteBuf)msg;
        IPEndPoint remote = packet?.Recipient() ?? (IPEndPoint)RemoteAddress();
        if (remote == null)
        {
            throw new InvalidOperationException("A datagram requires a recipient or a connected socket.");
        }

        int length = buffer.ReadableBytes();
        nint address = 0;
        if (length != 0 && !BufferMemoryLease.TryGetAddress(buffer.ReadableMemory, out address))
        {
            throw new InvalidOperationException("io_uring sendmsg requires stable direct memory.");
        }

        short segmentSize = packet is SegmentedDatagramPacket segmented ? (short)segmented.SegmentSize() : (short)0;
        return ScheduleSendmsg(remote, address, length, segmentSize, _outstandingWrites == 0);
    }

    private bool ScheduleSendmsg(IPEndPoint remote, nint address, int length, short segmentSize, bool first)
    {
        MsgHdrMemory hdr = _sendmsgHdrs.NextHdr();
        if (hdr == null)
        {
            return false;
        }

        long id = 0;
        try
        {
            hdr.Set(Socket, remote, address, length, segmentSize);
            int flags = first ? 0 : Native.MSG_DONTWAIT;
            id = Registration.Submit(IoUringIoOps.NewSendmsg(Fd(), 0, flags, hdr.Address(), hdr.Idx()));
            if (id == 0)
            {
                return false;
            }

            _sendmsgHdrs.SetId(hdr.Idx(), id);
            _outstandingWrites++;
            return true;
        }
        finally
        {
            if (id == 0)
            {
                _sendmsgHdrs.RestoreNextHdr(hdr);
            }
        }
    }

    protected override void WriteComplete(IoUringIoEvent evt)
    {
        int index = (int)evt.UserData();
        _sendmsgHdrs.SetId(index, MsgHdrMemoryArray.NO_ID);
        _retainedWriteBuffers?[index]?.Release();
        _sendmsgResArray[index] = evt.Res();
        if (--_outstandingWrites != 0)
        {
            return;
        }

        int count = _sendmsgHdrs.Length();
        _sendmsgHdrs.Clear();
        if (_retainedWriteBuffers != null)
        {
            _retainedWriteBuffers = null;
            return;
        }

        bool writtenSomething = false;
        _inWriteComplete = true;
        try
        {
            for (int i = 0; i < count; i++)
            {
                writtenSomething |= RemoveFromOutboundBuffer(_sendmsgResArray[i]);
            }
        }
        finally
        {
            _inWriteComplete = false;
        }

        if (!Closing && Registration != null)
        {
            if (!writtenSomething)
            {
                _pollOutId = Registration.Submit(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
            }
            else
            {
                Flush0();
            }
        }
    }

    private bool RemoveFromOutboundBuffer(int result)
    {
        if (result >= 0)
        {
            return OutboundBuffer().Remove();
        }

        if (result == Native.ERRNO_ECANCELED_NEGATIVE || result == Native.ERRNO_EAGAIN_NEGATIVE)
        {
            return false;
        }

        return OutboundBuffer().Remove(IoError("sendmsg", result));
    }

    protected override void PollOut(int result)
    {
        _pollOutId = 0;
        if (Closing || Registration == null)
        {
            return;
        }

        if (result >= 0)
        {
            Flush0();
        }
        else if (result != Native.ERRNO_ECANCELED_NEGATIVE)
        {
            HandleWriteError(IoError("poll", result));
        }
    }

    protected override void DoShutdownOutput()
    {
        // Output shutdown fails the outbound queue even if close is still waiting for SENDMSG.
        if (_outstandingWrites != 0 && _retainedWriteBuffers == null)
        {
            _retainedWriteBuffers = new IReferenceCounted[_sendmsgHdrs.Length()];
            OutboundBuffer().ForEachFlushedMessage(new RetainWriteBuffers(_sendmsgHdrs, _retainedWriteBuffers));
        }

        base.DoShutdownOutput();
    }

    private sealed class RetainWriteBuffers(MsgHdrMemoryArray headers, IReferenceCounted[] buffers)
        : ChannelOutboundBuffer.IMessageProcessor
    {
        private int _index;

        public bool ProcessMessage(object msg)
        {
            if (headers.Id(_index) != MsgHdrMemoryArray.NO_ID)
            {
                buffers[_index] = ((IReferenceCounted)msg).Retain();
            }

            return ++_index < buffers.Length;
        }
    }

    protected override void CancelOutstandingReads()
    {
        Cancel(_recvmsgHdrs, ReadOp);
    }

    protected override void CancelOutstandingWrites()
    {
        Cancel(_sendmsgHdrs, Native.IORING_OP_SENDMSG);
        if (_pollOutId != 0 && Registration != null)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _pollOutId, Native.IORING_OP_POLL_ADD));
        }
    }

    private void Cancel(MsgHdrMemoryArray headers, byte opcode)
    {
        for (int i = 0; Registration != null && i < headers.Length(); i++)
        {
            long id = headers.Id(i);
            if (id != MsgHdrMemoryArray.NO_ID)
            {
                Registration.Submit(IoUringIoOps.NewAsyncCancel(0, id, opcode));
            }
        }
    }

    protected override void DoClose()
    {
        base.DoClose();
        _recvmsgHdrs.Release();
        _sendmsgHdrs.Release();
    }
}
