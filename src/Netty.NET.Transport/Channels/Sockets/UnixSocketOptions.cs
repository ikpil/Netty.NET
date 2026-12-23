using System;
using System.Net.Sockets;

namespace Netty.NET.Transport.Channels.Sockets;

internal static class UnixSocketOptions
{
    // GetRawSocketOption and SetRawSocketOption take the native sys/socket.h values.
    internal const int BsdSolSocket = 0xffff;
    internal const int BsdSoSndLowAt = 0x1003;
    internal const int BsdTcpNoPush = 0x04;
    private const int BsdSoReusePort = 0x0200;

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
