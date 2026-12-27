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
using System.IO;
using Netty.NET.Common;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels.Uring;

internal sealed class IoUringFileRegion : IFileRegion
{
    private const short SPLICE_TO_PIPE = 1;
    private const short SPLICE_TO_SOCKET = 2;

    internal readonly DefaultFileRegion FileRegion;
    private LinuxSplice.SplicePipe _pipe;
    private long _transferred;
    private int _pipeLen = -1;

    internal IoUringFileRegion(DefaultFileRegion fileRegion)
    {
        FileRegion = fileRegion;
    }

    internal void Open()
    {
        FileRegion.Open();
        _pipe ??= new LinuxSplice.SplicePipe();
    }

    internal IoUringIoOps Splice(int fd)
    {
        return _pipeLen == -1 ? SpliceToPipe() : SpliceToSocket(fd, _pipeLen);
    }

    private IoUringIoOps SpliceToPipe()
    {
        int fd = (int)FileRegion.FileChannel().SafeFileHandle.DangerousGetHandle();
        int length = (int)Math.Min(Count() - Transferred(), int.MaxValue);
        return IoUringIoOps.NewSplice(fd, checked(Position() + Transferred()),
                (int)_pipe.PipeOut.DangerousGetHandle(), -1, length, LinuxSplice.SPLICE_F_MOVE, SPLICE_TO_PIPE);
    }

    private IoUringIoOps SpliceToSocket(int socket, int length)
    {
        return IoUringIoOps.NewSplice((int)_pipe.PipeIn.DangerousGetHandle(), -1, socket, -1,
                length, LinuxSplice.SPLICE_F_MOVE, SPLICE_TO_SOCKET);
    }

    internal int HandleResult(int result, short data)
    {
        if (data == SPLICE_TO_PIPE)
        {
            _transferred += result;
            _pipeLen = result;
            return 0;
        }

        if (data == SPLICE_TO_SOCKET)
        {
            _pipeLen -= result;
            if (_pipeLen == 0)
            {
                if (Transferred() >= Count())
                {
                    return -1;
                }

                _pipeLen = -1;
            }

            return result;
        }

        throw new ArgumentOutOfRangeException(nameof(data));
    }

    public long Position()
    {
        return FileRegion.Position();
    }

    public long Transferred()
    {
        return _transferred;
    }

    public long Count()
    {
        return FileRegion.Count();
    }

    public long TransferTo(Stream target, long position)
    {
        throw new NotSupportedException();
    }

    public int RefCnt()
    {
        return FileRegion.RefCnt();
    }

    public IFileRegion Retain()
    {
        FileRegion.Retain();
        return this;
    }

    IReferenceCounted IReferenceCounted.Retain()
    {
        return Retain();
    }

    public IFileRegion Retain(int increment)
    {
        FileRegion.Retain(increment);
        return this;
    }

    IReferenceCounted IReferenceCounted.Retain(int increment)
    {
        return Retain(increment);
    }

    public IFileRegion Touch()
    {
        FileRegion.Touch();
        return this;
    }

    IReferenceCounted IReferenceCounted.Touch()
    {
        return Touch();
    }

    public IFileRegion Touch(object hint)
    {
        FileRegion.Touch(hint);
        return this;
    }

    IReferenceCounted IReferenceCounted.Touch(object hint)
    {
        return Touch(hint);
    }

    public bool Release()
    {
        return Release(1);
    }

    public bool Release(int decrement)
    {
        if (!FileRegion.Release(decrement))
        {
            return false;
        }

        _pipe?.Dispose();
        return true;
    }
}
