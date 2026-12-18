/*
 * Copyright 2015 The Netty Project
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
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Netty.NET.Transport.Channels.Sockets;

internal static class LinuxSplice
{
    private const int O_CLOEXEC = 0x80000;
    private const int SPLICE_F_MOVE = 1;
    private const int SPLICE_F_NONBLOCK = 2;
    private const int EINTR = 4;
    private const int EAGAIN = 11;

    [DllImport("libc", EntryPoint = "pipe2", SetLastError = true)]
    private static extern int Pipe([Out] int[] descriptors, int flags);

    [DllImport("libc", EntryPoint = "splice", SetLastError = true)]
    private static extern nint Splice(SafeSocketHandle input, IntPtr inputOffset,
        SafeFileHandle output, IntPtr outputOffset, nuint length, int flags);

    [DllImport("libc", EntryPoint = "splice", SetLastError = true)]
    private static extern nint Splice(SafeFileHandle input, IntPtr inputOffset,
        SafeFileHandle output, ref long outputOffset, nuint length, int flags);

    internal sealed class SpliceFdTask(SafeFileHandle fd, int offset, int len)
    {
        internal readonly TaskCompletionSource Promise = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _offset = offset;
        private int _len = len;

        internal bool SpliceIn(SafeSocketHandle socket, IRecvByteBufAllocator.IHandle handle, out bool eof)
        {
            eof = false;
            if (_len == 0)
            {
                Promise.TrySetResult();
                return true;
            }

            try
            {
                var descriptors = new int[2];
                if (Pipe(descriptors, O_CLOEXEC) < 0)
                {
                    throw new IOException("pipe2 failed", new Win32Exception(Marshal.GetLastPInvokeError()));
                }

                using var pipeIn = new SafeFileHandle(descriptors[0], true);
                using var pipeOut = new SafeFileHandle(descriptors[1], true);
                int splicedIn = SpliceIn(socket, pipeOut, handle, out eof);
                if (splicedIn > 0)
                {
                    // Integer.MAX_VALUE is a special value which will result in splice forever.
                    if (_len != int.MaxValue)
                    {
                        _len -= splicedIn;
                    }

                    do
                    {
                        // Linux advances the supplied loff_t without changing the file position.
                        nint written = Splice(pipeIn, IntPtr.Zero, fd, ref _offset, (nuint)splicedIn,
                            SPLICE_F_NONBLOCK | SPLICE_F_MOVE);
                        if (written < 0)
                        {
                            int error = Marshal.GetLastPInvokeError();
                            if (error == EINTR)
                            {
                                continue;
                            }

                            throw new IOException("splice to file failed", new Win32Exception(error));
                        }

                        if (written == 0)
                        {
                            throw new IOException("splice to file made no progress.");
                        }

                        splicedIn -= (int)written;
                    } while (splicedIn > 0);

                    if (_len == 0)
                    {
                        Promise.TrySetResult();
                        return true;
                    }
                }

                return false;
            }
            catch (Exception cause)
            {
                Promise.TrySetException(cause);
                return true;
            }
        }

        private int SpliceIn(SafeSocketHandle socket, SafeFileHandle pipeOut,
            IRecvByteBufAllocator.IHandle handle, out bool eof)
        {
            eof = false;
            int length = Math.Min(handle.Guess(), _len);
            int splicedIn = 0;

            while (length > 0)
            {
                nint read = Splice(socket, IntPtr.Zero, pipeOut, IntPtr.Zero, (nuint)length,
                    SPLICE_F_NONBLOCK | SPLICE_F_MOVE);
                if (read < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == EINTR)
                    {
                        continue;
                    }

                    if (error != EAGAIN)
                    {
                        throw new IOException("splice from socket failed", new Win32Exception(error));
                    }

                    handle.LastBytesRead(0);
                    break;
                }

                handle.LastBytesRead((int)read);
                if (read == 0)
                {
                    eof = true;
                    break;
                }

                splicedIn += (int)read;
                length -= (int)read;
            }

            return splicedIn;
        }
    }
}
