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
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal abstract class AbstractIoUringStreamChannel : AbstractIoUringChannel, IDuplexChannel
{
    private static readonly int FILE_REGION_MAX_CHUNK_SIZE = Math.Clamp(
            SystemPropertyUtil.GetInt("io.netty.iouring.fileRegionChunkSize", 64 * 1024), 1, 16 * 1024 * 1024);

    private ByteBuf _fileRegionChunkBuf;
    private readonly PreferredDirectByteBufAllocator _directAllocator = new();
    private IoUringBufferRing _bufferRing;
    private bool _recvMultishot;
    private bool _firstRead;
    private ByteBuf _readBuffer;
    private long _writeId;
    private byte _writeOpCode;
    private bool _inWriteComplete;
    private bool _retainedWriteBuffer;
    private IReferenceCounted _writeBuffer;
    private ZeroCopyBatch _batch;
    private int _writevCount;
    private IReadOnlyList<IReferenceCounted> _retainedWritev;
    private long _nextZeroCopyUserData;
    private Dictionary<long, (IReferenceCounted Buffer, ZeroCopyBatch Batch)> _pendingZeroCopyWrites;
    private volatile bool _inputShutdown;
    private volatile bool _outputShutdown;

    protected AbstractIoUringStreamChannel(IChannel parent, Socket socket, bool active) : base(parent, socket, active)
    {
    }

    protected override void DoRegister()
    {
        base.DoRegister();
        short groupId = ((IoUringSocketChannelConfig)Config()).GetBufferGroupId();
        _bufferRing = groupId < 0 ? null : Registration.Attachment<IoUringIoHandler>().FindBufferRing(groupId);

        if (IsActive())
        {
            SchedulePollRdHup();
        }
    }

    protected override bool IsReadMultishot => _recvMultishot;

    protected override bool IsPollInFirst()
    {
        return _bufferRing == null || !_bufferRing.IsUsable();
    }

    protected override bool SocketIsEmpty(int flags)
    {
        return IoUring.IsCqeFSockNonEmptySupported() && (flags & Native.IORING_CQE_F_SOCK_NONEMPTY) == 0;
    }

    protected override byte ReadOp => Native.IORING_OP_RECV;
    protected override bool InputClosed => _inputShutdown;
    protected override bool WritePending => _writeId != 0;

    protected override long ScheduleRead0(bool first, bool socketIsEmpty)
    {
        _firstRead = first;
        _recvMultishot = false;
        if (_bufferRing != null && _bufferRing.IsUsable())
        {
            return ScheduleReadProviderBuffer(_bufferRing, first, socketIsEmpty);
        }

        var alloc = RecvBufAllocHandle();
        _directAllocator.UpdateAllocator(Alloc());
        ByteBuf buffer = alloc.Allocate(_directAllocator);
        try
        {
            int length = buffer.WritableBytes();
            alloc.AttemptedBytesRead(length);
            var ops = IoUringIoOps.NewRecv(Fd(), 0, CalculateRecvIoPrio(first, socketIsEmpty),
                first ? 0 : Native.MSG_DONTWAIT,
                IoUring.MemoryAddress(buffer) + buffer.WriterIndex(), length, NextOpsId());
            long id = Registration.Submit(ops);
            if (id == 0)
            {
                buffer.Release();
                return 0;
            }

            _readBuffer = buffer;
            return id;
        }
        catch
        {
            buffer.Release();
            throw;
        }
    }

    private static short CalculateRecvIoPrio(bool first, bool socketIsEmpty)
    {
        return first && socketIsEmpty && IoUring.IsCqeFSockNonEmptySupported()
                ? Native.IORING_RECVSEND_POLL_FIRST : (short)0;
    }

    private long ScheduleReadProviderBuffer(IoUringBufferRing bufferRing, bool first, bool socketIsEmpty)
    {
        _recvMultishot = IoUring.IsRecvMultishotEnabled();
        short ioPrio = _recvMultishot ? Native.IORING_RECV_MULTISHOT : CalculateRecvIoPrio(first, socketIsEmpty);
        int recvFlags = _recvMultishot || first ? 0 : Native.MSG_DONTWAIT;
        if (IoUring.IsRecvsendBundleEnabled())
        {
            ioPrio |= Native.IORING_RECVSEND_BUNDLE;
        }

        return Registration.Submit(IoUringIoOps.NewRecv(Fd(), Native.IOSQE_BUFFER_SELECT, ioPrio, recvFlags,
                0, 0, NextOpsId(), bufferRing.BufferGroupId()));
    }

    protected override void ReadComplete0(int result, int flags, short data, bool rearm)
    {
        ByteBuf buffer = _readBuffer;
        _readBuffer = null;
        if (Closing || Registration == null || _inputShutdown || result == Native.ERRNO_ECANCELED_NEGATIVE)
        {
            buffer?.Release();
            if (result > 0 && (flags & Native.IORING_CQE_F_BUFFER) != 0)
            {
                ReadProviderBuffers(result, flags, true);
            }

            return;
        }

        if (result == Native.ERRNO_NOBUFS_NEGATIVE && _bufferRing != null && buffer == null)
        {
            if (!_bufferRing.Expand())
            {
                Pipeline().FireUserEventTriggered(_bufferRing.GetExhaustedEvent());
            }

            ScheduleRead(_firstRead);
            return;
        }

        var alloc = RecvBufAllocHandle();
        if (result <= 0)
        {
            buffer?.Release();
            alloc.LastBytesRead(result == 0 ? -1 : 0);
            if (result == 0)
            {
                ShutdownInputOnEof();
            }

            FinishRead();
            if (result < 0 && result != Native.ERRNO_EAGAIN_NEGATIVE)
            {
                Pipeline().FireExceptionCaught(IoError("recv", result));
                _ = Close();
            }

            return;
        }

        if ((flags & Native.IORING_CQE_F_BUFFER) != 0)
        {
            ReadProviderBuffers(result, flags, false);
        }
        else
        {
            alloc.LastBytesRead(result);
            alloc.IncMessagesRead(1);
            buffer.WriterIndex(buffer.WriterIndex() + result);
            Pipeline().FireChannelRead(buffer);
        }

        if (ContinueReading() && !SocketIsEmpty(flags))
        {
            if (rearm)
            {
                ScheduleRead(false);
            }
        }
        else
        {
            FinishRead();
        }
    }

    private void ReadProviderBuffers(int read, int flags, bool discard)
    {
        short bid = (short)(flags >> Native.IORING_CQE_BUFFER_SHIFT);
        bool more = (flags & Native.IORING_CQE_F_BUF_MORE) != 0;
        var alloc = RecvBufAllocHandle();
        while (read > 0)
        {
            int attempted = _bufferRing.AttemptedBytesRead(bid);
            // UseBuffer may grow the ring. This bundle still wraps at the previous size.
            int allocated = _bufferRing.AllocatedBuffers();
            ByteBuf buffer = _bufferRing.UseBuffer(bid, read, more);
            int length = buffer.ReadableBytes();
            read -= length;
            if (discard)
            {
                buffer.Release();
            }
            else
            {
                alloc.AttemptedBytesRead(attempted);
                alloc.LastBytesRead(length);
                alloc.IncMessagesRead(1);
                Pipeline().FireChannelRead(buffer);
            }

            if (read > 0)
            {
                bid = _bufferRing.NextBid(bid, allocated);
                if (!discard && !ContinueReading())
                {
                    alloc.ReadComplete();
                    Pipeline().FireChannelReadComplete();
                    alloc.Reset(Config());
                }
            }
        }
    }

    private void ShutdownInputOnEof()
    {
        if (!((ISocketChannelConfig)Config()).IsAllowHalfClosure())
        {
            _ = Close();
            return;
        }

        _inputShutdown = true;
        try
        {
            Socket.Shutdown(SocketShutdown.Receive);
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.NotConnected)
        {
            // The remote endpoint has already disconnected.
        }
        catch (SocketException)
        {
            Pipeline().FireUserEventTriggered(ChannelInputShutdownEvent.INSTANCE);
            _ = Close();
            return;
        }

        Pipeline().FireUserEventTriggered(ChannelInputShutdownEvent.INSTANCE);
        Pipeline().FireUserEventTriggered(ChannelInputShutdownReadComplete.INSTANCE);
    }

    protected override object FilterOutboundMessage(object msg)
    {
        if (msg is DefaultFileRegion region && IoUring.IsSpliceSupported() &&
            (region.FileChannel() == null || region.FileChannel().GetType() == typeof(FileStream)))
        {
            return new IoUringFileRegion(region);
        }

        if (msg is IFileRegion)
        {
            return msg;
        }

        if (msg is not ByteBuf buffer)
        {
            throw new NotSupportedException("Expected a ByteBuf or IFileRegion.");
        }

        int length = buffer.ReadableBytes();
        if (length == 0 || buffer.TryGetReadOnlyMemory(buffer.ReaderIndex(), length, out var memory) &&
            BufferMemoryLease.TryGetAddress(memory, out _))
        {
            return buffer;
        }

        if (buffer is CompositeByteBuf && HasDirectComponents(buffer))
        {
            return buffer;
        }

        ByteBuf direct = Alloc().DirectBuffer(length);
        try
        {
            direct.WriteBytes(buffer, buffer.ReaderIndex(), length);
        }
        catch
        {
            direct.Release();
            throw;
        }

        buffer.Release();
        return direct;
    }

    private static bool HasDirectComponents(ByteBuf buffer)
    {
        int count = 0;
        foreach (var memory in buffer.ReadableSequence)
        {
            if (++count > IovArray.IOV_MAX || !BufferMemoryLease.TryGetAddress(memory, out _))
            {
                return false;
            }
        }

        return true;
    }

    internal sealed class IovBufferCollector : ChannelOutboundBuffer.IMessageProcessor
    {
        private List<IReferenceCounted> _buffers;
        private int _remaining;

        internal IReadOnlyList<IReferenceCounted> Collect(ChannelOutboundBuffer buffer, int count)
        {
            if (count == 0)
            {
                return Array.Empty<IReferenceCounted>();
            }

            var first = (ByteBuf)buffer.Current();
            if (buffer.Size() == 1 || (count == 1 && first.IsReadable()))
            {
                return new IReferenceCounted[] { first.Retain() };
            }

            _buffers = new List<IReferenceCounted>(Math.Min(count, buffer.Size()));
            _remaining = count;
            buffer.ForEachFlushedMessage(this);
            return _buffers;
        }

        public bool ProcessMessage(object msg)
        {
            var buffer = (ByteBuf)msg;
            if (buffer.IsReadable())
            {
                _buffers.Add(buffer.Retain());
                _remaining = RemainingIovs(buffer, _remaining);
            }

            return _remaining != 0;
        }

        private static int RemainingIovs(ByteBuf buffer, int remaining)
        {
            foreach (var memory in buffer.ReadableSequence)
            {
                if (!memory.IsEmpty && --remaining == 0)
                {
                    break;
                }
            }

            return remaining;
        }
    }

    internal override bool HasDoWriteLoop => true;

    protected override void DoWrite(ChannelOutboundBuffer outbound)
    {
        if (_writeId != 0 || _inWriteComplete || Closing || Registration == null)
        {
            return;
        }

        outbound.RemoveBytes(0);
        var config = (IoUringSocketChannelConfig)Config();
        try
        {
            IoUringIoOps ops;
            object current = outbound.Current();
            if (current is IoUringFileRegion region)
            {
                region.Open();
                _writeBuffer = region;
                ops = region.Splice(Fd());
            }
            else if (current is IFileRegion fileRegion)
            {
                ops = ScheduleWriteFileRegion(fileRegion);
            }
            else if (current is not ByteBuf buffer)
            {
                return;
            }
            else if (outbound.Size() > 1 || !buffer.ReadableSequence.IsSingleSegment)
            {
                int threshold = IoUring.IsSendmsgZcSupported() ? config.GetWriteZeroCopyThreshold() :
                        IoUringSocketChannelConfig.DISABLE_WRITE_ZERO_COPY;
                IovArray iov = Registration.Attachment<IoUringIoHandler>().IovArray();
                if (threshold == IoUringSocketChannelConfig.DISABLE_WRITE_ZERO_COPY)
                {
                    outbound.ForEachFlushedMessage(iov);
                    ops = IoUringIoOps.NewWritev(Fd(), 0, 0, iov.MemoryAddress(0), iov.Count(), NextOpsId());
                }
                else
                {
                    _batch = new ZeroCopyBatch(iov);
                    ops = _batch.ScheduleWriteMultiple(Fd(), outbound, threshold, Alloc(), ++_nextZeroCopyUserData);
                }

                if (ops.Opcode() == Native.IORING_OP_WRITEV)
                {
                    _writevCount = iov.Count();
                }
            }
            else
            {
                ops = ScheduleWriteSingle(buffer, config);
            }

            SubmitWrite(ops);
        }
        finally
        {
            if (_writeId == 0)
            {
                ReleaseFileRegionChunkBuf();
                ReleaseWriteBuffers();
            }
        }
    }

    private IoUringIoOps ScheduleWriteFileRegion(IFileRegion region)
    {
        if (_fileRegionChunkBuf == null)
        {
            long remaining = region.Count() - region.Transferred();
            if (remaining <= 0)
            {
                return IoUringIoOps.NewSend(Fd(), 0, 0, 0, 0, NextOpsId());
            }

            _fileRegionChunkBuf = Alloc().DirectBuffer((int)Math.Min(remaining, FILE_REGION_MAX_CHUNK_SIZE));
            using var target = new ByteBufOutputStream(_fileRegionChunkBuf);
            while (_fileRegionChunkBuf.WritableBytes() > 0 && region.Transferred() < region.Count())
            {
                // Stream.Write consumes its entire input, unlike WritableByteChannel.write.
                long written = region.GetType() == typeof(DefaultFileRegion)
                        ? ((DefaultFileRegion)region).TransferTo(target, region.Transferred(), _fileRegionChunkBuf.WritableBytes())
                        : region.TransferTo(target, region.Transferred());
                if (written <= 0)
                {
                    break;
                }
            }

            if (!_fileRegionChunkBuf.IsReadable())
            {
                throw new ChannelException($"FileRegion.TransferTo(...) produced 0 bytes (count={region.Count()}, transferred={region.Transferred()})");
            }
        }

        if (!BufferMemoryLease.TryGetAddress(_fileRegionChunkBuf.ReadableMemory, out nint address))
        {
            throw new InvalidOperationException("io_uring send requires stable direct memory.");
        }

        return IoUringIoOps.NewSend(Fd(), 0, 0, address,
                Math.Min(_fileRegionChunkBuf.ReadableBytes(), FILE_REGION_MAX_CHUNK_SIZE), NextOpsId());
    }

    private void ReleaseFileRegionChunkBuf()
    {
        _fileRegionChunkBuf?.Release();
        _fileRegionChunkBuf = null;
    }

    private IoUringIoOps ScheduleWriteSingle(ByteBuf buffer, IoUringSocketChannelConfig config)
    {
        if (!BufferMemoryLease.TryGetAddress(buffer.ReadableMemory, out nint address))
        {
            throw new InvalidOperationException("io_uring send requires stable direct memory.");
        }

        _writeBuffer = buffer;
        int length = buffer.ReadableBytes();
        if (IoUring.IsSendZcSupported() && config.ShouldWriteZeroCopy(length))
        {
            return IoUringIoOps.NewSendZc(Fd(), address, length, 0, ++_nextZeroCopyUserData, 0);
        }

        return IoUringIoOps.NewSend(Fd(), 0, 0, address, length, NextOpsId());
    }

    private void SubmitWrite(IoUringIoOps ops)
    {
        _writeOpCode = ops.Opcode();
        _writeId = Registration.Submit(ops);
        if (_writeId == 0)
        {
            throw new ClosedChannelException();
        }
    }

    private void RetainWriteBuffers()
    {
        if (_writeBuffer != null && !_retainedWriteBuffer)
        {
            _writeBuffer.Retain();
            _retainedWriteBuffer = true;
        }

        if (_writevCount != 0 && _retainedWritev == null)
        {
            _retainedWritev = new IovBufferCollector().Collect(OutboundBuffer(), _writevCount);
        }

        _batch?.Retain();
    }

    private void ReleaseWriteBuffers()
    {
        if (_retainedWriteBuffer)
        {
            _writeBuffer.Release();
            _retainedWriteBuffer = false;
        }

        _writeBuffer = null;
        _writevCount = 0;
        if (_retainedWritev != null)
        {
            foreach (var buffer in _retainedWritev)
            {
                buffer.Release();
            }

            _retainedWritev = null;
        }

        _batch?.Release();
        _batch = null;
    }

    protected override void PollOut(int result)
    {
        _writeId = 0;
        if (Closing || Registration == null || OutboundBuffer().IsClosed)
        {
            ReleaseFileRegionChunkBuf();
            return;
        }

        if (result < 0)
        {
            ReleaseFileRegionChunkBuf();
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

    protected override void WriteComplete(IoUringIoEvent evt)
    {
        if ((evt.Flags() & Native.IORING_CQE_F_NOTIF) != 0)
        {
            var pending = _pendingZeroCopyWrites[evt.UserData()];
            _pendingZeroCopyWrites.Remove(evt.UserData());
            pending.Buffer?.Release();
            pending.Batch?.Release();
            return;
        }

        // The kernel may keep the payload beyond write completion. Transfer ownership
        // before RemoveBytes can notify a listener, even if output was shut down.
        if ((evt.Flags() & Native.IORING_CQE_F_MORE) != 0)
        {
            RetainWriteBuffers();
            _batch?.FreeDescriptors();
            _pendingZeroCopyWrites ??= new();
            _pendingZeroCopyWrites.Add(evt.UserData(), (_writeBuffer, _batch));
            _retainedWriteBuffer = false;
            _writeBuffer = null;
            _batch = null;
        }
        else
        {
            ReleaseWriteBuffers();
        }

        _writeId = 0;
        if (OutboundBuffer().IsClosed)
        {
            ReleaseFileRegionChunkBuf();
            return;
        }

        int result = evt.Res();
        if (result < 0 && result != Native.ERRNO_EAGAIN_NEGATIVE)
        {
            ReleaseFileRegionChunkBuf();
        }

        if (result >= 0)
        {
            // A write listener can flush while RemoveBytes is still updating the queue.
            _inWriteComplete = true;
            try
            {
                if (evt.Opcode() == Native.IORING_OP_SPLICE)
                {
                    HandleWriteCompleteFileRegion((IoUringFileRegion)OutboundBuffer().Current(), result,
                            (short)evt.UserData());
                }
                else if (OutboundBuffer().Current() is IFileRegion region)
                {
                    HandleWriteCompleteGenericFileRegion(region, result);
                }
                else
                {
                    OutboundBuffer().RemoveBytes(result);
                }
            }
            finally
            {
                _inWriteComplete = false;
            }
        }

        if (Closing || Registration == null || result == Native.ERRNO_ECANCELED_NEGATIVE)
        {
            return;
        }

        if (result == Native.ERRNO_EAGAIN_NEGATIVE)
        {
            SubmitWrite(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
        }
        else if (result < 0)
        {
            HandleWriteError(IoError(Native.OpToStr(evt.Opcode()), result));
        }
        else
        {
            Flush0();
        }
    }

    private void HandleWriteCompleteGenericFileRegion(IFileRegion region, int result)
    {
        _fileRegionChunkBuf?.SkipBytes(result);
        OutboundBuffer().Progress(result);
        if (_fileRegionChunkBuf != null && _fileRegionChunkBuf.IsReadable())
        {
            SubmitWrite(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
            return;
        }

        ReleaseFileRegionChunkBuf();
        if (region.Transferred() >= region.Count())
        {
            OutboundBuffer().Remove();
        }
    }

    private void HandleWriteCompleteFileRegion(IoUringFileRegion region, int result, short data)
    {
        try
        {
            if (result == 0 && region.Count() > 0)
            {
                DefaultFileRegion.Validate(region.FileRegion, region.Transferred());
                SubmitWrite(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
                return;
            }

            int progress = region.HandleResult(result, data);
            if (progress == -1)
            {
                OutboundBuffer().Remove();
            }
            else if (progress > 0)
            {
                OutboundBuffer().Progress(progress);
            }
        }
        catch (Exception cause)
        {
            HandleWriteError(cause);
        }
    }

    protected override void CancelOutstandingWrites()
    {
        if (_writeId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _writeId, _writeOpCode));
        }
    }

    public bool IsInputShutdown()
    {
        return _inputShutdown || !IsActive();
    }

    public bool IsOutputShutdown()
    {
        return _outputShutdown || !IsActive();
    }

    public bool IsShutdown()
    {
        return IsInputShutdown() && IsOutputShutdown();
    }

    public Task ShutdownInputAsync()
    {
        return OnLoopAsync(() =>
        {
            Socket.Shutdown(SocketShutdown.Receive);
            _inputShutdown = true;
            DoClearReadPending();
        });
    }

    protected override void DoClose()
    {
        RetainWriteBuffers();
        base.DoClose();
    }

    protected override void DoShutdownOutput()
    {
        // The outbound queue is about to release messages still referenced by the kernel.
        RetainWriteBuffers();
        Socket.Shutdown(SocketShutdown.Send);
        _outputShutdown = true;
    }

    public Task ShutdownOutputAsync()
    {
        return OnLoopAsync(() => ShutdownOutput(null));
    }

    public async Task ShutdownAsync()
    {
        try
        {
            await ShutdownOutputAsync().ConfigureAwait(false);
        }
        finally
        {
            await ShutdownInputAsync().ConfigureAwait(false);
        }
    }
}
