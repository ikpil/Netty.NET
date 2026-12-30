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

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringIoOps : IIoOps
{
    private readonly byte _opcode;
    private readonly byte _flags;
    private readonly short _ioPrio;
    private readonly int _fd;
    private readonly long _union1;
    private readonly long _union2;
    private readonly int _len;
    private readonly int _union3;
    private readonly long _userData;
    private readonly short _union4;
    private readonly short _personality;
    private readonly int _union5;
    private readonly long _union6;

    public IoUringIoOps(byte opcode, byte flags, short ioPrio, int fd, long union1, long union2, int len, int union3,
        long data, short union4, short personality, int union5, long union6)
    {
        _opcode = opcode;
        _flags = flags;
        _ioPrio = ioPrio;
        _fd = fd;
        _union1 = union1;
        _union2 = union2;
        _len = len;
        _union3 = union3;
        _userData = data;
        _union4 = union4;
        _personality = personality;
        _union5 = union5;
        _union6 = union6;
    }

    internal static IoUringIoOps NewPollAdd(int fd, byte flags, int mask, int len, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_POLL_ADD, flags, 0, fd, 0, 0, len, mask, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewRecv(int fd, byte flags, short ioPrio, int recvFlags, long address, int length,
            short data, short bid = 0)
    {
        return new IoUringIoOps(Native.IORING_OP_RECV, flags, ioPrio, fd, 0, address, length, recvFlags, data, bid, 0, 0, 0);
    }

    internal static IoUringIoOps NewConnect(int fd, byte flags, long address, short data)
    {
        return NewConnect(fd, flags, address, MsgHdrMemory.SIZEOF_SOCKADDR_STORAGE, data);
    }

    internal static IoUringIoOps NewConnect(int fd, byte flags, long address, int addrLen, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_CONNECT, flags, 0, fd, addrLen,
                address, 0, 0, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewRecvmsg(int fd, byte flags, int msgFlags, long address, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_RECVMSG, flags, 0, fd, 0, address, 1, msgFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewSendmsg(int fd, byte flags, int msgFlags, long address, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_SENDMSG, flags, 0, fd, 0, address, 1, msgFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewSendZc(int fd, long address, int length, int flags, long data, int zcFlags)
    {
        return new IoUringIoOps(Native.IORING_OP_SEND_ZC, 0, unchecked((sbyte)zcFlags), fd,
            0, address, length, flags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewSendmsgZc(int fd, byte flags, int msgFlags, long address, long data)
    {
        return new IoUringIoOps(Native.IORING_OP_SENDMSG_ZC, flags, 0, fd, 0, address, 1, msgFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewSplice(int fdIn, long offIn, int fdOut, long offOut, int length,
            int spliceFlags, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_SPLICE, 0, 0, fdOut, offOut, offIn, length, spliceFlags,
                data, 0, 0, fdIn, 0);
    }

    internal static IoUringIoOps NewWritev(int fd, byte flags, int writevFlags, long address, int length, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_WRITEV, flags, 0, fd, 0, address, length, writevFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewSend(int fd, byte flags, int sendFlags, long address, int length, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_SEND, flags, 0, fd, 0, address, length, sendFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewAccept(int fd, byte flags, int acceptFlags, short ioPrio,
        long acceptedAddressMemoryAddress, long acceptedAddressLengthMemoryAddress, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_ACCEPT, flags, ioPrio, fd, acceptedAddressLengthMemoryAddress,
            acceptedAddressMemoryAddress, 0, acceptFlags, data, 0, 0, 0, 0);
    }

    internal static IoUringIoOps NewAsyncCancel(byte flags, long userData, short data)
    {
        return new IoUringIoOps(Native.IORING_OP_ASYNC_CANCEL, flags, 0, -1, 0, userData, 0, 0, data, 0, 0, 0, 0);
    }

    internal byte Opcode()
    {
        return _opcode;
    }

    internal byte Flags()
    {
        return _flags;
    }

    internal short IoPrio()
    {
        return _ioPrio;
    }

    internal int Fd()
    {
        return _fd;
    }

    internal long Union1()
    {
        return _union1;
    }

    internal long Union2()
    {
        return _union2;
    }

    internal int Len()
    {
        return _len;
    }

    internal int Union3()
    {
        return _union3;
    }

    internal long UserData()
    {
        return _userData;
    }

    internal short Union4()
    {
        return _union4;
    }

    internal short Personality()
    {
        return _personality;
    }

    internal int Union5()
    {
        return _union5;
    }

    internal long Union6()
    {
        return _union6;
    }

    public override string ToString()
    {
        return FormattableString.Invariant($"IOUringIoOps{{opcode={_opcode}, flags={_flags}, ioPrio={_ioPrio}, fd={_fd}, union1={_union1}, union2={_union2}, len={_len}, union3={_union3}, data={_userData}, union4={_union4}, personality={_personality}, union5={_union5}, union6={_union6}}}");
    }
}
