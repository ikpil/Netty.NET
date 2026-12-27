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
    internal const int SPLICE_F_MOVE = 1;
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

    [DllImport("libc", EntryPoint = "splice", SetLastError = true)]
    private static extern nint Splice(SafeFileHandle input, IntPtr inputOffset,
        SafeSocketHandle output, IntPtr outputOffset, nuint length, int flags);

    internal sealed class SplicePipe : IDisposable
    {
        internal readonly SafeFileHandle PipeIn;
        internal readonly SafeFileHandle PipeOut;

        internal SplicePipe()
        {
            var descriptors = new int[2];
            if (Pipe(descriptors, O_CLOEXEC) < 0)
            {
                throw new IOException("pipe2 failed", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            PipeIn = new SafeFileHandle(descriptors[0], true);
            PipeOut = new SafeFileHandle(descriptors[1], true);
        }

        public void Dispose()
        {
            PipeIn.Dispose();
            PipeOut.Dispose();
        }
    }

    internal abstract class SpliceInTask(int len, TaskCreationOptions options)
    {
        internal readonly TaskCompletionSource Promise = new(options);
        protected int Remaining = len;

        internal abstract bool SpliceIn(SafeSocketHandle socket, IRecvByteBufAllocator.IHandle handle, out bool eof);

        protected int SpliceIn(SafeSocketHandle socket, SafeFileHandle pipeOut,
            IRecvByteBufAllocator.IHandle handle, out bool eof)
        {
            eof = false;
            int length = Math.Min(handle.Guess(), Remaining);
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

    // Complete on the event loop so a listener can enqueue the next splice before ordinary reads resume.
    internal sealed class SpliceInChannelTask(NioSocketChannel source, NioSocketChannel target, int len)
        : SpliceInTask(len, TaskCreationOptions.None)
    {
        internal override bool SpliceIn(SafeSocketHandle socket, IRecvByteBufAllocator.IHandle handle, out bool eof)
        {
            eof = false;
            if (Remaining == 0)
            {
                Promise.TrySetResult();
                return true;
            }

            try
            {
                // All sources writing to this target share its pipe to preserve outbound ordering.
                SplicePipe pipe = target.GetSplicePipe();
                int splicedIn = SpliceIn(socket, pipe.PipeOut, handle, out eof);
                if (splicedIn > 0)
                {
                    if (Remaining != int.MaxValue)
                    {
                        Remaining -= splicedIn;
                    }

                    bool autoRead = source.Config().IsAutoRead();
                    var output = new SpliceOutTask(pipe.PipeIn, source, splicedIn, autoRead,
                        Remaining == 0 ? Promise : null);
                    Task write = target.WriteTransportAsync(output, default);
                    target.FlushTransport();
                    if (!write.IsCompletedSuccessfully)
                    {
                        if (autoRead && !write.IsCompleted)
                        {
                            source.Config().SetAutoRead(false);
                        }

                        _ = OperationComplete(write, autoRead);
                    }
                }

                return Remaining == 0;
            }
            catch (Exception cause)
            {
                Promise.TrySetException(cause);
                return true;
            }
        }

        private async Task OperationComplete(Task write, bool autoRead)
        {
            try
            {
                await write.ConfigureAwait(false);
            }
            catch (Exception cause)
            {
                if (autoRead && source.IsOpen())
                {
                    source.Config().SetAutoRead(true);
                }

                Promise.TrySetException(cause);
            }
        }
    }

    internal sealed class SpliceOutTask(SafeFileHandle pipeIn, NioSocketChannel source, int len,
        bool autoRead, TaskCompletionSource promise)
    {
        private int _remaining = len;

        internal bool SpliceOut(SafeSocketHandle socket)
        {
            for (;;)
            {
                nint written = Splice(pipeIn, IntPtr.Zero, socket, IntPtr.Zero, (nuint)_remaining,
                    SPLICE_F_NONBLOCK | SPLICE_F_MOVE);
                if (written >= 0)
                {
                    _remaining -= (int)written;
                    return _remaining == 0;
                }

                int error = Marshal.GetLastPInvokeError();
                if (error == EAGAIN)
                {
                    return false;
                }

                if (error != EINTR)
                {
                    throw new IOException("splice to socket failed", new Win32Exception(error));
                }
            }
        }

        internal void Complete()
        {
            if (autoRead)
            {
                source.Config().SetAutoRead(true);
            }

            promise?.TrySetResult();
        }
    }

    internal sealed class SpliceFdTask(SafeFileHandle fd, int offset, int len)
        : SpliceInTask(len, TaskCreationOptions.RunContinuationsAsynchronously)
    {
        private long _offset = offset;

        internal override bool SpliceIn(SafeSocketHandle socket, IRecvByteBufAllocator.IHandle handle, out bool eof)
        {
            eof = false;
            if (Remaining == 0)
            {
                Promise.TrySetResult();
                return true;
            }

            try
            {
                using var pipe = new SplicePipe();
                int splicedIn = SpliceIn(socket, pipe.PipeOut, handle, out eof);
                if (splicedIn > 0)
                {
                    // Integer.MAX_VALUE is a special value which will result in splice forever.
                    if (Remaining != int.MaxValue)
                    {
                        Remaining -= splicedIn;
                    }

                    do
                    {
                        // Linux advances the supplied loff_t without changing the file position.
                        nint written = Splice(pipe.PipeIn, IntPtr.Zero, fd, ref _offset, (nuint)splicedIn,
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

                    if (Remaining == 0)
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
    }
}
