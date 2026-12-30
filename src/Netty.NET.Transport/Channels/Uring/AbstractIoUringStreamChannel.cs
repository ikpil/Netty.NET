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
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal abstract class AbstractIoUringStreamChannel : AbstractIoUringChannel, IDuplexChannel
{
    private static readonly IInternalLogger Logger = InternalLoggerFactory.GetInstance(typeof(AbstractIoUringStreamChannel));
    private static readonly int FILE_REGION_MAX_CHUNK_SIZE = Math.Clamp(
            SystemPropertyUtil.GetInt("io.netty.iouring.fileRegionChunkSize", 64 * 1024), 1, 16 * 1024 * 1024);

    private TaskCompletionSource _connectPromise;
    private long _connectId;
    private byte _connectOp;
    private GCHandle _remoteAddressMemory;
    private EndPoint _requestedRemoteAddress;
    private MsgHdrMemoryArray _headers;
    private ByteBuf _fastOpenData;
    private int _fastOpenBytes;

    private ByteBuf _fileRegionChunkBuf;
    private readonly PreferredDirectByteBufAllocator _directAllocator = new();
    private IoUringBufferRing _bufferRing;
    private bool _recvMultishot;
    private bool _firstRead;
    private ByteBuf _readBuffer;
    private long _writeId;
    private byte _writeOpCode;
    private bool _inWriteComplete;
    private IReferenceCounted _writeBuffer;
    private ZeroCopyBatch _batch;
    private int _writevCount;
    private IReadOnlyList<IReferenceCounted> _retainedWriteBuffers;
    private PendingZeroCopyWrites _pendingZeroCopyWrites;
    private volatile bool _inputShutdown;
    private volatile bool _outputShutdown;

    protected AbstractIoUringStreamChannel(IChannel parent, Socket socket, bool active) : base(parent, socket, active)
    {
    }

    protected override IChannelConfig NewConfig()
    {
        return new IoUringSocketChannelConfig(this, Socket);
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Socket.Bind(address);
        return Task.CompletedTask;
    }

    protected override EndPoint RemoteAddress0()
    {
        return IsActive() && _requestedRemoteAddress != null
                ? AbstractNioChannel.Normalize(_requestedRemoteAddress) : base.RemoteAddress0();
    }

    protected override async Task DoConnectAsync(EndPoint remote, EndPoint local, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Closing)
        {
            throw new ClosedChannelException();
        }

        if (IsActive())
        {
            throw new SocketException((int)SocketError.IsConnected);
        }

        if (_connectId != 0)
        {
            throw new SocketException((int)SocketError.AlreadyInProgress);
        }

        bool unix = Socket.AddressFamily == AddressFamily.Unix;
        if (unix ? remote is not UnixDomainSocketEndPoint : remote is not IPEndPoint)
        {
            throw new NotSupportedException();
        }

        if (local != null)
        {
            await DoBindAsync(local, cancellationToken);
        }

        _requestedRemoteAddress = remote is IPEndPoint address ? new IPEndPoint(address.Address, address.Port) : remote;
        if (!unix && IoUring.IsTcpFastOpenClientSideAvailable() &&
            Config().TryGetOption(ChannelOption.TCP_FASTOPEN_CONNECT, out bool fastOpen) && fastOpen)
        {
            OutboundBuffer().AddFlush();
            if (OutboundBuffer().Current() is ByteBuf initialData)
            {
                _fastOpenData = initialData;
                initialData.Retain();
            }
        }

        SubmitConnect();

        var promise = new TaskCompletionSource();
        _connectPromise = promise;
        using var timeout = new CancellationTokenSource();
        int timeoutMillis = Config().GetConnectTimeoutMillis();
        if (timeoutMillis > 0)
        {
            _ = EventLoop().ScheduleAsync(() =>
            {
                if (promise.TrySetException(new ConnectTimeoutException("connection timed out: " + remote)))
                {
                    _ = Close();
                }
            }, TimeSpan.FromMilliseconds(timeoutMillis), timeout.Token);
        }

        using var cancellation = cancellationToken.Register(() => ExecuteOnLoop(() =>
        {
            if (promise.TrySetCanceled(cancellationToken))
            {
                _ = Close();
            }
        }));

        try
        {
            await promise.Task.ConfigureAwait(false);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    private void SubmitConnect()
    {
        try
        {
            if (_fastOpenData != null)
            {
                _headers = new MsgHdrMemoryArray(1);
                MsgHdrMemory header = _headers.NextHdr();
                FillTFOInitData(header, (IPEndPoint)_requestedRemoteAddress, _fastOpenData);
                SubmitConnect(IoUringIoOps.NewSendmsg(Fd(), 0, Native.MSG_FASTOPEN, header.Address(), NextOpsId()));
            }
            else if (_requestedRemoteAddress is UnixDomainSocketEndPoint domain)
            {
                var bytes = new byte[Native.SIZEOF_SOCKADDR_UN];
                int addrLen = SockaddrIn.SetUds(bytes, domain);
                _remoteAddressMemory = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                SubmitConnect(IoUringIoOps.NewConnect(Fd(), 0, _remoteAddressMemory.AddrOfPinnedObject(), addrLen, NextOpsId()));
            }
            else
            {
                var bytes = new byte[MsgHdrMemory.SIZEOF_SOCKADDR_STORAGE];
                MsgHdrMemory.SetSocketAddress(Socket, (IPEndPoint)_requestedRemoteAddress, bytes);
                _remoteAddressMemory = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                SubmitConnect(IoUringIoOps.NewConnect(Fd(), 0, _remoteAddressMemory.AddrOfPinnedObject(), NextOpsId()));
            }
        }
        finally
        {
            if (_connectId == 0)
            {
                FreeConnectMemory();
            }
        }
    }

    private void FillTFOInitData(MsgHdrMemory header, IPEndPoint remote, ByteBuf initialData)
    {
        if (initialData.TryGetReadOnlyMemory(initialData.ReaderIndex(), initialData.ReadableBytes(), out var memory) &&
            BufferMemoryLease.TryGetAddress(memory, out nint address))
        {
            header.Set(Socket, remote, address, initialData.ReadableBytes(), 0);
            return;
        }

        // Send any components that do not fit after connect.
        IovArray iov = Registration.Attachment<IoUringIoHandler>().IovArray();
        iov.Add(initialData, initialData.ReaderIndex(), initialData.ReadableBytes());
        header.SetWithIovArrayAddress(Socket, remote, iov.MemoryAddress(0), iov.Count(), 0);
    }

    private void SubmitConnect(IoUringIoOps ops)
    {
        _connectOp = ops.Opcode();
        _connectId = Registration.Submit(ops);
        if (_connectId == 0)
        {
            throw new ClosedChannelException();
        }
    }

    private void FreeConnectMemory()
    {
        if (_remoteAddressMemory.IsAllocated)
        {
            _remoteAddressMemory.Free();
        }

        _fastOpenBytes = 0;
        _headers?.Release();
        _headers = null;
        _fastOpenData?.Release();
        _fastOpenData = null;
    }

    private void RemoveFastOpenData()
    {
        int bytes = _fastOpenBytes;
        _fastOpenBytes = 0;
        if (bytes > 0 && IsActive() && ReferenceEquals(_fastOpenData, OutboundBuffer().Current()))
        {
            OutboundBuffer().RemoveBytes(bytes);
        }
    }

    protected override void Flush0()
    {
        if (_fastOpenData == null || !IsActive())
        {
            base.Flush0();
        }
    }

    protected override void ConnectComplete(int result)
    {
        _connectId = 0;
        var promise = _connectPromise;
        try
        {
            if (promise.Task.IsCompleted)
            {
                return;
            }

            if (_connectOp == Native.IORING_OP_SENDMSG && result is Native.ERRNO_EINPROGRESS_NEGATIVE or 0)
            {
                // No Fast Open cookie. Connect normally and send the initial data after activation.
                FreeConnectMemory();
                SubmitConnect();
                return;
            }

            if (_connectOp == Native.IORING_OP_POLL_ADD && result >= 0)
            {
                const int SO_ERROR = 4;
                result = -UnixSocketOptions.GetInt(Socket, LinuxSocketOptions.SolSocket, SO_ERROR);
            }

            if (result is Native.ERRNO_EINPROGRESS_NEGATIVE or Native.ERROR_EALREADY_NEGATIVE)
            {
                SubmitConnect(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
                return;
            }

            if (result < 0)
            {
                Marshal.SetLastPInvokeError(-result);
                throw new SocketException();
            }

            _fastOpenBytes = result;
            SetActive(true);
            SchedulePollRdHup();
            promise.TrySetResult();

            // Connect listeners may flush. Remove the bytes sent with the SYN before allowing another write.
            RemoveFastOpenData();
        }
        catch (Exception error)
        {
            if (!promise.TrySetException(AnnotateConnectException(error, _requestedRemoteAddress)))
            {
                throw;
            }
        }
        finally
        {
            if (_connectId == 0)
            {
                _connectPromise = null;
                FreeConnectMemory();
                if (IsActive() && !Closing)
                {
                    Flush0();
                }
            }
        }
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

    protected virtual bool ShouldCompleteReadLoop(int flags, bool multishot)
    {
        return SocketIsEmpty(flags);
    }

    protected override byte ReadOp => Native.IORING_OP_RECV;
    protected override bool InputClosed => _inputShutdown;
    protected override bool WritePending => _connectId != 0 || _writeId != 0;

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

        if (ContinueReading() && !ShouldCompleteReadLoop(flags, IsReadMultishot))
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

    protected void ShutdownInputOnEof()
    {
        if (!((ISocketChannelConfig)Config()).IsAllowHalfClosure())
        {
            _ = Close();
            return;
        }

        try
        {
            ShutdownInput0();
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
            else if (current is ByteBuf buffer && (outbound.Size() > 1 || !buffer.ReadableSequence.IsSingleSegment))
            {
                ScheduleWriteMultiple(outbound, buffer, config);
                return;
            }
            else
            {
                if (current != null)
                {
                    ScheduleWriteSingle(current);
                }

                return;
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
            using var target = new ByteBufOutputStream(_fileRegionChunkBuf) { LimitTransferToWritableBytes = true };

            while (_fileRegionChunkBuf.WritableBytes() > 0 && region.Transferred() < region.Count())
            {
                long written = region.TransferTo(target, region.Transferred());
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

    private void ScheduleWriteMultiple(ChannelOutboundBuffer outbound, ByteBuf first, IoUringSocketChannelConfig config)
    {
        int threshold = IoUring.IsSendmsgZcSupported() ? config.GetWriteZeroCopyThreshold() :
            IoUringSocketChannelConfig.DISABLE_WRITE_ZERO_COPY;
        IovArray iov = Registration.Attachment<IoUringIoHandler>().IovArray();
        int offset = iov.Count();
        if (threshold == IoUringSocketChannelConfig.DISABLE_WRITE_ZERO_COPY)
        {
            outbound.ForEachFlushedMessage(iov);
        }
        else
        {
            _batch ??= new ZeroCopyBatch();
            try
            {
                outbound.ForEachFlushedMessage(_batch.Scan(threshold, iov));
            }
            catch (Exception)
            {
                ScheduleWriteSingle(first);
                return;
            }

            if (_batch.ScannedLarge() && _batch.AllocateMerged(Alloc()))
            {
                try
                {
                    _batch.Collect(outbound, iov, offset);
                }
                catch (Exception)
                {
                    _batch.Release();
                    ScheduleWriteSingle(first);
                    return;
                }

                long address = _batch.WriteMsgHdr(iov, offset);
                SubmitWrite(IoUringIoOps.NewSendmsgZc(Fd(), 0, 0, address, NextZeroCopyUserData()));
                return;
            }
        }

        _writevCount = iov.Count() - offset;
        SubmitWrite(IoUringIoOps.NewWritev(Fd(), 0, 0, iov.MemoryAddress(offset), _writevCount, NextOpsId()));
    }

    protected virtual void ScheduleWriteSingle(object message)
    {
        var buffer = (ByteBuf)message;
        var config = (IoUringSocketChannelConfig)Config();
        if (!BufferMemoryLease.TryGetAddress(buffer.ReadableMemory, out nint address))
        {
            throw new InvalidOperationException("io_uring send requires stable direct memory.");
        }

        _writeBuffer = buffer;
        int length = buffer.ReadableBytes();
        if (IoUring.IsSendZcSupported() && config.ShouldWriteZeroCopy(length))
        {
            SubmitWrite(IoUringIoOps.NewSendZc(Fd(), address, length, 0, NextZeroCopyUserData(), 0));
        }
        else
        {
            SubmitWrite(IoUringIoOps.NewSend(Fd(), 0, 0, address, length, NextOpsId()));
        }
    }

    private long NextZeroCopyUserData()
    {
        _pendingZeroCopyWrites ??= new PendingZeroCopyWrites();
        return _pendingZeroCopyWrites.NextUserData();
    }

    protected void SubmitWrite(IoUringIoOps ops)
    {
        _writeOpCode = ops.Opcode();
        if (_writeOpCode is Native.IORING_OP_SEND_ZC or Native.IORING_OP_SENDMSG_ZC)
        {
            try
            {
                _writeId = Registration.Submit(ops);
            }
            finally
            {
                if (_writeId == 0)
                {
                    _pendingZeroCopyWrites.Recycle(ops.UserData());
                }
            }

            return;
        }

        _writeId = Registration.Submit(ops);
        if (_writeId == 0)
        {
            throw new ClosedChannelException();
        }
    }

    private void PrepareToDiscardOutboundMessages()
    {
        if (_retainedWriteBuffers != null || _writeId == 0 || _writeOpCode == Native.IORING_OP_POLL_ADD)
        {
            return;
        }

        _retainedWriteBuffers = RetainWriteBuffers();
    }

    private IReadOnlyList<IReferenceCounted> RetainWriteBuffers()
    {
        if (_writeOpCode == Native.IORING_OP_SENDMSG_ZC)
        {
            return _batch.Retain();
        }

        if (_writeOpCode == Native.IORING_OP_WRITEV)
        {
            return new IovBufferCollector().Collect(OutboundBuffer(), _writevCount);
        }

        return _writeBuffer == null ? Array.Empty<IReferenceCounted>() : [_writeBuffer.Retain()];
    }

    private void ReleaseWriteBuffers()
    {
        if (_retainedWriteBuffers != null)
        {
            foreach (var buffer in _retainedWriteBuffers)
            {
                ReferenceCountUtil.SafeRelease(buffer);
            }

            _retainedWriteBuffers = null;
        }

        _writeBuffer = null;
        _writevCount = 0;
        _batch?.Release();
    }

    protected override void PollOut(int result)
    {
        if (_connectId != 0)
        {
            ConnectComplete(result);
            return;
        }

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

    private void TakeSendZcBuffers(byte op, long data)
    {
        var write = _pendingZeroCopyWrites.Register(data);
        if (_retainedWriteBuffers != null)
        {
            // The outbound queue may already be empty. Adopt its saved references without retaining again.
            foreach (var buffer in _retainedWriteBuffers)
            {
                write.Add(buffer);
            }

            _retainedWriteBuffers = null;
        }
        else if (op == Native.IORING_OP_SENDMSG_ZC)
        {
            _batch.TransferTo(write);
        }
        else
        {
            write.Add(_writeBuffer.Retain());
        }

        _writeBuffer = null;
        _batch?.FreeDescriptors();
    }

    protected override void WriteComplete(IoUringIoEvent evt)
    {
        if (evt.Opcode() is Native.IORING_OP_SEND_ZC or Native.IORING_OP_SENDMSG_ZC)
        {
            if ((evt.Flags() & Native.IORING_CQE_F_NOTIF) != 0)
            {
                _pendingZeroCopyWrites.Release(evt.UserData());
                return;
            }

            _writeId = 0;
            _writeOpCode = 0;
            if ((evt.Flags() & Native.IORING_CQE_F_MORE) != 0)
            {
                // Establish notification ownership before RemoveBytes can notify a write listener.
                TakeSendZcBuffers(evt.Opcode(), evt.UserData());
            }
            else
            {
                _pendingZeroCopyWrites.Recycle(evt.UserData());
                ReleaseWriteBuffers();
            }
        }
        else
        {
            ReleaseWriteBuffers();
            _writeId = 0;
        }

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
                else if (evt.Opcode() == Native.IORING_OP_SENDMSG)
                {
                    OutboundBuffer().Remove();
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
            string operation = evt.Opcode() switch
            {
                Native.IORING_OP_SEND_ZC => "io_uring sendzc",
                Native.IORING_OP_SENDMSG_ZC => "io_uring sendmsg_zc",
                _ => Native.OpToStr(evt.Opcode())
            };
            HandleWriteError(IoError(operation, result));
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
        if (_connectId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _connectId, _connectOp));
            _connectPromise?.TrySetException(new ClosedChannelException());
        }

        if (_writeId != 0)
        {
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _writeId, _writeOpCode));
        }
    }

    public bool IsInputShutdown()
    {
        return _inputShutdown || !IsOpen();
    }

    public bool IsOutputShutdown()
    {
        return _outputShutdown || !IsOpen();
    }

    public bool IsShutdown()
    {
        return IsInputShutdown() && IsOutputShutdown();
    }

    public Task ShutdownInputAsync()
    {
        return OnLoopAsync(() =>
        {
            ShutdownInput0();
            DoClearReadPending();
        });
    }

    private void ShutdownInput0()
    {
        EnsureOpen();
        if (_inputShutdown)
        {
            return;
        }

        _inputShutdown = true;
        Socket.Shutdown(SocketShutdown.Receive);
    }

    protected override void DoClose()
    {
        RemoveFastOpenData();
        PrepareToDiscardOutboundMessages();
        base.DoClose();
    }

    protected override void DoShutdownOutput()
    {
        RemoveFastOpenData();
        // The outbound queue is about to release messages still referenced by the kernel.
        PrepareToDiscardOutboundMessages();
        _outputShutdown = true;
        Socket.Shutdown(SocketShutdown.Send);
    }

    public Task ShutdownOutputAsync()
    {
        return OnLoopAsync(() => ShutdownOutput(null));
    }

    public async Task ShutdownAsync()
    {
        Exception outputFailure = null;
        try
        {
            await ShutdownOutputAsync().ConfigureAwait(false);
        }
        catch (Exception cause)
        {
            outputFailure = cause;
        }

        try
        {
            await ShutdownInputAsync().ConfigureAwait(false);
        }
        catch (Exception cause) when (outputFailure != null)
        {
            Logger.Info("Exception suppressed because a previous exception occurred.", cause);
        }

        if (outputFailure != null)
        {
            ExceptionDispatchInfo.Throw(outputFailure);
        }
    }
}
