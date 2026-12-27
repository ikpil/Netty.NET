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
using System.Net.Sockets;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal abstract class AbstractIoUringStreamChannel : AbstractIoUringChannel, IDuplexChannel
{
    private readonly PreferredDirectByteBufAllocator _directAllocator = new();
    private ByteBuf _readBuffer;
    private ByteBuf _writeBuffer;
    private TaskCompletionSource _writePromise;
    private long _writeId;
    private bool _pollOutScheduled;
    private volatile bool _inputShutdown;
    private volatile bool _outputShutdown;

    protected AbstractIoUringStreamChannel(IChannel parent, Socket socket, bool active) : base(parent, socket, active)
    {
    }

    protected override void DoRegister()
    {
        base.DoRegister();
        if (IsActive())
        {
            SchedulePollRdHup();
        }
    }

    protected override bool IsPollInFirst()
    {
        return true;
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
        var alloc = RecvBufAllocHandle();
        _directAllocator.UpdateAllocator(Alloc());
        ByteBuf buffer = alloc.Allocate(_directAllocator);
        try
        {
            int length = buffer.WritableBytes();
            alloc.AttemptedBytesRead(length);
            var ops = IoUringIoOps.NewRecv(Fd(), 0, 0, first ? 0 : Native.MSG_DONTWAIT,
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

    protected override void ReadComplete0(int result, int flags, bool rearm)
    {
        ByteBuf buffer = _readBuffer;
        _readBuffer = null;
        if (Closing || Registration == null || _inputShutdown || result == Native.ERRNO_ECANCELED_NEGATIVE)
        {
            buffer.Release();
            return;
        }

        var alloc = RecvBufAllocHandle();
        if (result <= 0)
        {
            buffer.Release();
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

        alloc.LastBytesRead(result);
        alloc.IncMessagesRead(1);
        buffer.WriterIndex(buffer.WriterIndex() + result);
        Pipeline().FireChannelRead(buffer);
        if (ContinueReading() && !SocketIsEmpty(flags))
        {
            ScheduleRead(false);
        }
        else
        {
            FinishRead();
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
        if (msg is not ByteBuf buffer)
        {
            throw new NotSupportedException("Expected a ByteBuf.");
        }

        int length = buffer.ReadableBytes();
        if (length == 0 || buffer.TryGetReadOnlyMemory(buffer.ReaderIndex(), length, out var memory) &&
            BufferMemoryLease.TryGetAddress(memory, out _))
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

    protected override Task DoWrite(object msg)
    {
        if (Closing || Registration == null)
        {
            return Task.FromException(new ClosedChannelException());
        }

        var buffer = (ByteBuf)msg;
        if (!buffer.IsReadable())
        {
            return Task.CompletedTask;
        }

        // AbstractChannel keeps the buffer retained until this task completes.
        _writeBuffer = buffer;
        _writePromise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task task = _writePromise.Task;
        ScheduleWrite();
        return task;
    }

    private void ScheduleWrite(bool pollOut = false)
    {
        try
        {
            if (pollOut)
            {
                _writeId = Registration.Submit(IoUringIoOps.NewPollAdd(Fd(), 0, Native.POLLOUT, 0, 0));
                if (_writeId == 0)
                {
                    throw new ClosedChannelException();
                }

                _pollOutScheduled = true;
                return;
            }

            if (!BufferMemoryLease.TryGetAddress(_writeBuffer.ReadableMemory, out nint address))
            {
                throw new InvalidOperationException("io_uring send requires stable direct memory.");
            }

            var ops = IoUringIoOps.NewSend(Fd(), 0, 0, address, _writeBuffer.ReadableBytes(), NextOpsId());
            _writeId = Registration.Submit(ops);
            if (_writeId == 0)
            {
                throw new ClosedChannelException();
            }
        }
        catch (Exception cause)
        {
            _writePromise.TrySetException(cause);
            _writeBuffer = null;
            _writePromise = null;
        }
    }

    protected override void PollOut(int result)
    {
        _writeId = 0;
        _pollOutScheduled = false;
        if (result >= 0 && !Closing && Registration != null)
        {
            ScheduleWrite();
            return;
        }

        WriteComplete(result < 0 ? result : Native.ERRNO_ECANCELED_NEGATIVE);
    }

    protected override void WriteComplete(int result)
    {
        _writeId = 0;
        if (result > 0)
        {
            _writeBuffer.SkipBytes(result);
        }

        if (_writeBuffer.IsReadable() && (result >= 0 || result == Native.ERRNO_EAGAIN_NEGATIVE) &&
            !Closing && Registration != null)
        {
            ScheduleWrite(result <= 0);
            return;
        }

        if (!_writeBuffer.IsReadable())
        {
            _writePromise.TrySetResult();
        }
        else
        {
            _writePromise.TrySetException(result < 0 ? IoError("send", result) : new ClosedChannelException());
        }

        _writeBuffer = null;
        _writePromise = null;
    }

    protected override void CancelOutstandingWrites()
    {
        if (_writeId != 0)
        {
            byte op = _pollOutScheduled ? Native.IORING_OP_POLL_ADD : Native.IORING_OP_SEND;
            Registration.Submit(IoUringIoOps.NewAsyncCancel(0, _writeId, op));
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

    protected override void DoShutdownOutput()
    {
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
