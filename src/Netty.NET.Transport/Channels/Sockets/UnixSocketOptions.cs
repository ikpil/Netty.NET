using System;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Netty.NET.Transport.Channels.Sockets;

internal static class UnixSocketOptions
{
    // GetRawSocketOption and SetRawSocketOption take the native sys/socket.h values.
    internal const int BsdSolSocket = 0xffff;
    internal const int BsdSoSndLowAt = 0x1003;
    internal const int BsdTcpNoPush = 0x04;
    private const int BsdSoReusePort = 0x0200;

    // Darwin sys/un.h. At SOL_SOCKET, option 1 would read SO_DEBUG instead.
    private const int SolLocal = 0;
    private const int LocalPeerCred = 1;
    private const int LocalPeerPid = 2;

    internal static PeerCredentials GetPeerCredentials(Socket socket)
    {
        // Darwin xucred has a version, uid, short group count, padding and 16 gids.
        const int groupsOffset = 12;
        const int maxGroups = 16;
        Span<byte> credentials = stackalloc byte[groupsOffset + maxGroups * sizeof(int)];
        int length;

        try
        {
            length = socket.GetRawSocketOption(SolLocal, LocalPeerCred, credentials);
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.NotConnected)
        {
            // A listener or unconnected stream has no peer identity.
            return new PeerCredentials(0, -1);
        }

        if (length != credentials.Length || BitConverter.ToInt32(credentials) != 0)
        {
            throw new SocketException((int)SocketError.Fault);
        }

        int uid = BitConverter.ToInt32(credentials[4..]);
        int count = BitConverter.ToInt16(credentials[8..]);
        if (count > maxGroups)
        {
            throw new SocketException((int)SocketError.Fault);
        }

        // Darwin may populate cr_gid (the first group) without setting cr_ngroups.
        int[] gids = MemoryMarshal.Cast<byte, int>(credentials[groupsOffset..])[..Math.Max(1, count)].ToArray();
        int pid;

        try
        {
            pid = GetInt(socket, SolLocal, LocalPeerPid);
        }
        catch (SocketException)
        {
            pid = 0;
        }

        return new PeerCredentials(pid, uid, gids);
    }

    // FreeBSD sys/socket.h defines accept_filter_arg as af_name[16] followed by af_arg[240].
    private const int SoAcceptFilter = 0x1000;
    private const int FilterNameSize = 16;
    internal const int AcceptFilterSize = 256;

    internal static AcceptFilter GetAcceptFilter(Socket socket)
    {
        Span<byte> data = stackalloc byte[AcceptFilterSize];
        int length = socket.GetRawSocketOption(BsdSolSocket, SoAcceptFilter, data);

        return DecodeAcceptFilter(data[..length]);
    }

    internal static void SetAcceptFilter(Socket socket, AcceptFilter filter)
    {
        Span<byte> data = stackalloc byte[AcceptFilterSize];
        EncodeAcceptFilter(filter, data);
        socket.SetRawSocketOption(BsdSolSocket, SoAcceptFilter, data);
    }

    internal static AcceptFilter DecodeAcceptFilter(ReadOnlySpan<byte> data)
    {
        if (data.Length != AcceptFilterSize)
        {
            throw new ChannelException("Invalid accept_filter_arg length.");
        }

        return new AcceptFilter(ReadField(data[..FilterNameSize]), ReadField(data[FilterNameSize..]));
    }

    private static string ReadField(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }

    internal static void EncodeAcceptFilter(AcceptFilter filter, Span<byte> data)
    {
        WriteField(filter.FilterName(), data[..FilterNameSize]);
        WriteField(filter.FilterArgs(), data[FilterNameSize..AcceptFilterSize]);
    }

    private static void WriteField(string value, Span<byte> field)
    {
        if (Encoding.UTF8.GetByteCount(value) > field.Length)
        {
            throw new ChannelException("setsockopt() failed: accept filter field overflow");
        }

        field.Clear();
        Encoding.UTF8.GetBytes(value, field);
        // Netty uses strlcat, reserving the last byte even for an exact fit.
        field[^1] = 0;
    }

    internal static int? IPv6TrafficClassOption(Socket socket)
    {
        if (socket.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return null;
        }

        // IPV6_TCLASS in Linux uapi/linux/in6.h and Darwin netinet6/in6.h.
        if (OperatingSystem.IsLinux())
        {
            return 67;
        }

        return OperatingSystem.IsMacOS() ? 36 : null;
    }

    internal static (int Level, int Name)? ReusePortOption()
    {
        if (OperatingSystem.IsLinux())
        {
            return (LinuxSocketOptions.SolSocket, LinuxSocketOptions.SoReusePort);
        }

        if (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
        {
            return (BsdSolSocket, BsdSoReusePort);
        }

        return null;
    }

    private static bool IsSupported()
    {
        return OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD();
    }

    internal static bool TryGetOption(Socket socket, ChannelOption option, out object value)
    {
        try
        {
            switch (option)
            {
                case IntegerUnixChannelOption integer when IsSupported():
                    value = GetInt(socket, integer.Level(), integer.Optname());
                    return true;
                case RawUnixChannelOption raw when IsSupported():
                    Memory<byte> bytes = new byte[raw.Length()];
                    socket.GetRawSocketOption(raw.Level(), raw.Optname(), bytes.Span);
                    value = bytes;
                    return true;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        value = null;
        return false;
    }

    internal static bool TrySetOption(Socket socket, ChannelOption option, object value)
    {
        try
        {
            switch (option)
            {
                case IntegerUnixChannelOption integer when IsSupported():
                    SetInt(socket, integer.Level(), integer.Optname(), (int)value);
                    return true;
                case RawUnixChannelOption raw when IsSupported():
                    socket.SetRawSocketOption(raw.Level(), raw.Optname(), ((Memory<byte>)value).Span);
                    return true;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return false;
    }

    internal static int GetInt(Socket socket, int level, int option)
    {
        Span<byte> value = stackalloc byte[sizeof(int)];
        int length = socket.GetRawSocketOption(level, option, value);
        return BitConverter.ToInt32(value[..length]);
    }

    internal static void SetInt(Socket socket, int level, int option, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BitConverter.TryWriteBytes(bytes, value);
        socket.SetRawSocketOption(level, option, bytes);
    }
}
