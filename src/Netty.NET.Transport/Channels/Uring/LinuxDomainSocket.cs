/*
 * Copyright 2017 The Netty Project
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
using System.Text;

namespace Netty.NET.Transport.Channels.Uring;

internal static class LinuxDomainSocket
{
    private const int AT_FDCWD = -100;
    private const int AT_SYMLINK_NOFOLLOW = 0x100;
    private const uint STATX_TYPE = 1;
    private const int S_IFMT = 0xf000;
    private const int S_IFSOCK = 0xc000;

    // statx has a fixed Linux ABI across architectures, unlike struct stat.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(28)]
        internal ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Stat(int dir, string path, int flags, uint mask, out Statx stat);

    [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
    private static extern int Unlink(string path);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    private static extern int BindNative(SafeSocketHandle fd, byte[] address, uint length);

    internal static bool DeleteDomainSocketFile(string path)
    {
        return !string.IsNullOrEmpty(path) && !path.Contains('\0') &&
            Stat(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, STATX_TYPE, out Statx stat) == 0 &&
            (stat.Mode & S_IFMT) == S_IFSOCK && Unlink(path) == 0;
    }

    internal static string Path(UnixDomainSocketEndPoint endpoint)
    {
        var address = endpoint.Serialize();
        ReadOnlySpan<byte> path = address.Buffer.Span[Native.SOCKADDR_UN_OFFSETOF_SUN_PATH..address.Size];
        return Encoding.UTF8.GetString(!path.IsEmpty && path[0] != 0 && path[^1] == 0 ? path[..^1] : path);
    }

    // The native Unix socket API also accepts a pathname filling sun_path without a final NUL.
    internal static SocketAddress Address(ReadOnlySpan<byte> path)
    {
        if (path.Length > Native.MAX_SUN_PATH_LEN)
        {
            const int ENAMETOOLONG = 36;
            Marshal.SetLastPInvokeError(ENAMETOOLONG);
            throw new SocketException();
        }

        int length = path.Length;
        if (length < Native.MAX_SUN_PATH_LEN && !path.IsEmpty && path[0] != 0)
        {
            length++;
        }

        var address = new SocketAddress(AddressFamily.Unix, Native.SOCKADDR_UN_OFFSETOF_SUN_PATH + length);
        path.CopyTo(address.Buffer.Span[Native.SOCKADDR_UN_OFFSETOF_SUN_PATH..]);
        return address;
    }

    internal static void Bind(Socket socket, UnixDomainSocketEndPoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string path = Path(endpoint);
        var address = Address(Encoding.UTF8.GetBytes(path));
        DeleteDomainSocketFile(path);
        // Native bind leaves filesystem cleanup to the channel, including the socket type check.
        if (BindNative(socket.SafeHandle, address.Buffer.Span[..address.Size].ToArray(), (uint)address.Size) != 0)
        {
            throw new SocketException();
        }
    }
}
