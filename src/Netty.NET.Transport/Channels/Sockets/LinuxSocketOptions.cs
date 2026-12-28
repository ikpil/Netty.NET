using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Netty.NET.Transport.Channels.Sockets;

internal static class LinuxSocketOptions
{
    // Linux UAPI values from asm-generic/socket.h, linux/in.h and linux/tcp.h.
    internal const int SolSocket = 1;
    internal const int SoReusePort = 15;
    internal const int SoPeerCred = 17;
    internal const int IpFreeBind = 15;
    internal const int IpBindAddressNoPort = 24;
    internal const int TcpCork = 3;
    internal const int TcpMaxSegment = 2;
    internal const int TcpInfo = 11;
    internal const int TcpDeferAccept = 9;
    internal const int TcpQuickAck = 12;
    internal const int TcpFastOpen = 23;
    internal const int TcpFastOpenConnect = 30;
    internal const int TcpNotSentLowAt = 25;

    internal static int GetInt(Socket socket, int level, int option)
    {
        return UnixSocketOptions.GetInt(socket, level, option);
    }

    internal static void SetInt(Socket socket, int level, int option, int value)
    {
        UnixSocketOptions.SetInt(socket, level, option, value);
    }

    internal static bool GetFlag(Socket socket, int level, int option)
    {
        return GetInt(socket, level, option) != 0;
    }

    internal static void SetFlag(Socket socket, int level, int option, bool enabled)
    {
        SetInt(socket, level, option, enabled ? 1 : 0);
    }

    // Reads a native int option as the value type of its ChannelOption: bool flags,
    // unsigned 32-bit thresholds exposed as long, and plain int values.
    internal static object GetOptionValue(Socket socket, ChannelOption option, int level, int name)
    {
        int raw = GetInt(socket, level, name);
        return option switch
        {
            ChannelOption<bool> => raw != 0,
            ChannelOption<long> => (long)unchecked((uint)raw),
            _ => raw
        };
    }

    internal static void SetOptionValue(Socket socket, int level, int name, object value)
    {
        int raw;

        if (value is long threshold)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(threshold);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(threshold, (long)uint.MaxValue);

            raw = unchecked((int)threshold);
        }
        else
        {
            raw = value is bool enabled ? enabled ? 1 : 0 : (int)value;
        }

        SetInt(socket, level, name, raw);
    }

    internal static PeerCredentials GetPeerCredentials(Socket socket)
    {
        // Linux struct ucred contains a PID, UID, and GID in native byte order.
        Span<byte> value = stackalloc byte[3 * sizeof(int)];
        int length = socket.GetRawSocketOption(SolSocket, SoPeerCred, value);
        if (length != value.Length)
        {
            throw new SocketException((int)SocketError.Fault);
        }

        int pid = BitConverter.ToInt32(value);
        int uid = BitConverter.ToInt32(value[sizeof(int)..]);
        int gid = BitConverter.ToInt32(value[(2 * sizeof(int))..]);
        return new PeerCredentials(pid, uid, gid);
    }

    internal static void GetTcpInfo(Socket socket, LinuxTcpInfo info)
    {
        Span<byte> value = stackalloc byte[LinuxTcpInfo.NativeLength];
        int length = socket.GetRawSocketOption((int)SocketOptionLevel.Tcp, TcpInfo, value);
        if (length != value.Length)
        {
            throw new SocketException((int)SocketError.Fault);
        }

        info.Update(value);
    }

    internal static EndPoint LocalDomainSocketAddress(Socket socket, UnixDomainSocketEndPoint template)
    {
        byte[] bytes = new byte[SocketAddress.GetMaximumAddressSize(AddressFamily.Unix)];
        uint length = (uint)bytes.Length;
        if (GetSocketName(socket.SafeHandle, bytes, ref length) != 0)
        {
            throw new SocketException();
        }

        var address = new SocketAddress(AddressFamily.Unix, checked((int)length));
        bytes.AsSpan(0, address.Size).CopyTo(address.Buffer.Span);
        return template.Create(address);
    }

    internal static IPEndPoint GetLocalEndpoint(Socket socket)
    {
        var template = new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        var address = template.Serialize();
        byte[] bytes = new byte[address.Size];
        uint length = (uint)bytes.Length;
        if (GetSocketName(socket.SafeHandle, bytes, ref length) != 0)
        {
            throw new SocketException();
        }

        if (length != bytes.Length)
        {
            throw new SocketException((int)SocketError.Fault);
        }

        bytes.CopyTo(address.Buffer.Span);
        return (IPEndPoint)template.Create(address);
    }

    [DllImport("libc", EntryPoint = "connect", SetLastError = true)]
    internal static extern int ConnectNative(SafeSocketHandle socket, byte[] address, uint length);

    [DllImport("libc", EntryPoint = "getsockname", SetLastError = true)]
    private static extern int GetSocketName(SafeSocketHandle socket, [Out] byte[] address, ref uint length);
}
