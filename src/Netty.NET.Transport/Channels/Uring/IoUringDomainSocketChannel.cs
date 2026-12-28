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

using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringDomainSocketChannel : AbstractIoUringStreamChannel
{
    private MsgHdrMemoryArray _writeMsgHdrMemory;
    private MsgHdrMemoryArray _readMsgHdrMemory;
    private SafeFileHandle _pendingSendFd;
    private bool _receivingFd;
    private UnixDomainSocketEndPoint _local;

    public IoUringDomainSocketChannel() : base(null, NewDomainSocket(), false)
    {
    }

    internal IoUringDomainSocketChannel(IChannel parent, Socket socket) : base(parent, socket, true)
    {
    }

    protected override Task DoBindAsync(EndPoint address, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint = (UnixDomainSocketEndPoint)address;
        LinuxDomainSocket.Bind(Socket, endpoint);
        _local = endpoint;
        return Task.CompletedTask;
    }

    protected override EndPoint LocalAddress0()
    {
        EndPoint local = _local ?? base.LocalAddress0();
        // A native connect bypasses the managed endpoint cache for an unbound client.
        if (local == null && IsActive() && RemoteAddress0() is UnixDomainSocketEndPoint remote)
        {
            return LinuxSocketOptions.LocalDomainSocketAddress(Socket, remote);
        }

        return local;
    }

    internal SafeSocketHandle Descriptor()
    {
        return Socket.SafeHandle;
    }

    protected override object FilterOutboundMessage(object msg)
    {
        return msg is SafeSocketHandle or SafeFileHandle ? msg : base.FilterOutboundMessage(msg);
    }

    protected override void ScheduleWriteSingle(object message)
    {
        if (message is not SafeHandle descriptor)
        {
            base.ScheduleWriteSingle(message);
            return;
        }

        _writeMsgHdrMemory ??= new MsgHdrMemoryArray(1);
        // The caller may close the original handle before the kernel completes SENDMSG.
        _pendingSendFd = Native.DuplicateFd(descriptor);
        try
        {
            MsgHdrMemory header = _writeMsgHdrMemory.Hdr(0);
            header.SetScmRightsFd(_pendingSendFd.DangerousGetHandle().ToInt32());
            SubmitWrite(IoUringIoOps.NewSendmsg(Fd(), 0, 0, header.Address(), header.Idx()));
        }
        catch
        {
            ClosePendingSendFd();
            _writeMsgHdrMemory.Release();
            _writeMsgHdrMemory = null;
            throw;
        }
    }

    private void ClosePendingSendFd()
    {
        _pendingSendFd?.Dispose();
        _pendingSendFd = null;
    }

    protected override void WriteComplete(IoUringIoEvent evt)
    {
        if (evt.Opcode() == Native.IORING_OP_SENDMSG)
        {
            ClosePendingSendFd();
        }

        base.WriteComplete(evt);
    }

    private bool ReadFileDescriptors()
    {
        return ((IoUringSocketChannelConfig)Config()).GetReadMode() == DomainSocketReadMode.FILE_DESCRIPTORS;
    }

    protected override bool IsPollInFirst()
    {
        return !ReadFileDescriptors() && base.IsPollInFirst();
    }

    protected override byte ReadOp => _receivingFd ? Native.IORING_OP_RECVMSG : base.ReadOp;

    protected override long ScheduleRead0(bool first, bool socketIsEmpty)
    {
        _receivingFd = ReadFileDescriptors();
        return _receivingFd ? ScheduleRecvReadFd() : base.ScheduleRead0(first, socketIsEmpty);
    }

    private long ScheduleRecvReadFd()
    {
        _readMsgHdrMemory ??= new MsgHdrMemoryArray(1);
        MsgHdrMemory header = _readMsgHdrMemory.Hdr(0);
        header.PrepRecvReadFd();
        long id = Registration.Submit(IoUringIoOps.NewRecvmsg(Fd(), 0, 0, header.Address(), header.Idx()));
        if (id == 0)
        {
            _readMsgHdrMemory.Release();
            _readMsgHdrMemory = null;
        }

        return id;
    }

    protected override void ReadComplete0(int result, int flags, short data, bool rearm)
    {
        if (!_receivingFd)
        {
            base.ReadComplete0(result, flags, data, rearm);
            return;
        }

        if (result == Native.ERRNO_ECANCELED_NEGATIVE)
        {
            return;
        }

        try
        {
            if (result == 0)
            {
                ShutdownInputOnEof();
                return;
            }

            if (result < 0)
            {
                throw IoError("io_uring recvmsg", result);
            }

            SafeFileHandle descriptor = _readMsgHdrMemory.Hdr(0).GetScmRightsFd();
            if (Closing || Registration == null)
            {
                descriptor.Dispose();
                return;
            }

            var alloc = RecvBufAllocHandle();
            alloc.LastBytesRead(descriptor.DangerousGetHandle().ToInt32());
            alloc.IncMessagesRead(1);
            Pipeline().FireChannelRead(descriptor);
        }
        finally
        {
            FinishRead();
        }
    }

    protected override void Unregistered()
    {
        base.Unregistered();
        _readMsgHdrMemory?.Release();
        _readMsgHdrMemory = null;
        _writeMsgHdrMemory?.Release();
        _writeMsgHdrMemory = null;
    }

    protected override bool AllowMultiShotPollIn()
    {
        return false;
    }

    protected override bool SocketIsEmpty(int flags)
    {
        return IoUring.IsUnixDomainSocketInqSupported() && base.SocketIsEmpty(flags);
    }

    protected override bool ShouldCompleteReadLoop(int flags, bool multishot)
    {
        // Without SO_INQ only one-shot recv can signal the end of a batch via EAGAIN.
        return IoUring.IsUnixDomainSocketInqSupported() ? SocketIsEmpty(flags) : multishot;
    }
}
