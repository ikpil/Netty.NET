/*
 * Copyright 2012 The Netty Project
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
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Sockets;

/// <summary>Socket options mapped to the CLR socket owned by a connected stream channel.</summary>
/**
 * The default {@link SocketChannelConfig} implementation.
 */
// one implementation serves the connected TCP stream and the Unix domain stream. The domain stream keeps the separate
// receive/send buffer and half-closure option set of Java's private NioDomainSocketChannelConfig; Linux-only TCP
// stream options stay on the TCP stream. Typed accessors wrap native socket errors and disposed sockets
// in ChannelException, as the Java socket reports both failures as SocketException.
public class DefaultSocketChannelConfig : DefaultChannelConfig, ISocketChannelConfig
{
    protected readonly Socket JavaSocket;
    private volatile bool _allowHalfClosure;
    private volatile DomainSocketReadMode _readMode = DomainSocketReadMode.BYTES;
    private bool _tcpFastOpenConnect;
    private LinuxTcpMd5Keys _tcpMd5Keys;

    /**
     * Creates a new instance.
     */
    // CLR: TCP_NODELAY is enabled once by the NioSocketChannel constructor, under the same
    // PlatformDependent.canEnableTcpNoDelayByDefault() guard and ignoring any failure, so lazy Config creation
    // cannot overwrite a caller or accepted-socket choice made afterwards.
    public DefaultSocketChannelConfig(IChannel channel, Socket javaSocket) : base(channel)
    {
        JavaSocket = javaSocket ?? throw new ArgumentNullException(nameof(javaSocket));
    }

    protected override void AutoReadCleared()
    {
        if (Channel is AbstractChannel channel)
        {
            channel.ClearReadPending();
        }
    }

    private static readonly ChannelOption[] StreamOptions = {
        ChannelOption.SO_RCVBUF, ChannelOption.SO_SNDBUF, ChannelOption.TCP_NODELAY,
        ChannelOption.SO_KEEPALIVE, ChannelOption.SO_REUSEADDR, ChannelOption.SO_LINGER,
        ChannelOption.IP_TOS, ChannelOption.ALLOW_HALF_CLOSURE
    };
    private static readonly ChannelOption[] BsdStreamOptions =
        [.. StreamOptions, ChannelOption.SO_SNDLOWAT, ChannelOption.TCP_NOPUSH];

    private static readonly ChannelOption[] DomainStreamOptions = {
        ChannelOption.SO_RCVBUF, ChannelOption.SO_SNDBUF, ChannelOption.ALLOW_HALF_CLOSURE,
        ChannelOption.DOMAIN_SOCKET_READ_MODE
    };
    private static readonly (ChannelOption Option, int Level, int Name)[] LinuxStreamOptions = {
        (ChannelOption.IP_BIND_ADDRESS_NO_PORT, (int)SocketOptionLevel.IP, LinuxSocketOptions.IpBindAddressNoPort),
        (ChannelOption.TCP_CORK, (int)SocketOptionLevel.Tcp, LinuxSocketOptions.TcpCork),
        (ChannelOption.TCP_QUICKACK, (int)SocketOptionLevel.Tcp, LinuxSocketOptions.TcpQuickAck),
        (ChannelOption.TCP_NOTSENT_LOWAT, (int)SocketOptionLevel.Tcp, LinuxSocketOptions.TcpNotSentLowAt)
    };
    private bool IsBsdTcp => IsTcpStream && (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD());
    private ChannelOption[] SupportedSocketOptions => JavaSocket.AddressFamily == AddressFamily.Unix
        ? DomainStreamOptions : IsBsdTcp ? BsdStreamOptions : StreamOptions;
    private bool IsLinuxTcp => OperatingSystem.IsLinux() && JavaSocket.ProtocolType == ProtocolType.Tcp;
    private bool IsTcpStream => JavaSocket.ProtocolType == ProtocolType.Tcp;
    private ReadOnlySpan<(ChannelOption Option, int Level, int Name)> LinuxOptions => IsLinuxTcp ? LinuxStreamOptions : [];

    public override IReadOnlyDictionary<ChannelOption, object> GetOptions()
    {
        var values = new Dictionary<ChannelOption, object>(base.GetOptions());

        foreach (var option in SupportedSocketOptions)
        {
            if (TryGetValue(option, out var value))
            {
                values[option] = value;
            }
        }

        foreach (var option in LinuxOptions)
        {
            if (TryGetValue(option.Option, out var value))
            {
                values[option.Option] = value;
            }
        }

        if (IsTcpStream)
        {
            values[ChannelOption.TCP_FASTOPEN_CONNECT] = Volatile.Read(ref _tcpFastOpenConnect);
        }

        return values;
    }

    internal DomainSocketReadMode GetReadMode()
    {
        return _readMode;
    }

    private void SetReadMode(DomainSocketReadMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (mode == DomainSocketReadMode.FILE_DESCRIPTORS && !UnixDomainSocket.SupportsFileDescriptors)
        {
            throw new PlatformNotSupportedException("File descriptor passing requires Linux or macOS.");
        }

        _readMode = mode;
    }

    protected override bool TryGetValue(ChannelOption option, out object value)
    {
        if (option == ChannelOption.DOMAIN_SOCKET_READ_MODE && JavaSocket.AddressFamily == AddressFamily.Unix)
        {
            value = GetReadMode();
            return true;
        }

        if (Array.IndexOf(SupportedSocketOptions, option) >= 0)
        {
            if (ReferenceEquals(option, ChannelOption.SO_RCVBUF))
            {
                value = GetReceiveBufferSize();
            }
            else if (ReferenceEquals(option, ChannelOption.SO_SNDBUF))
            {
                value = GetSendBufferSize();
            }
            else if (ReferenceEquals(option, ChannelOption.TCP_NODELAY))
            {
                value = IsTcpNoDelay();
            }
            else if (ReferenceEquals(option, ChannelOption.SO_KEEPALIVE))
            {
                value = IsKeepAlive();
            }
            else if (ReferenceEquals(option, ChannelOption.SO_REUSEADDR))
            {
                value = IsReuseAddress();
            }
            else if (ReferenceEquals(option, ChannelOption.SO_LINGER))
            {
                value = GetSoLinger();
            }
            else if (ReferenceEquals(option, ChannelOption.IP_TOS))
            {
                value = GetTrafficClass();
            }
            else if (ReferenceEquals(option, ChannelOption.ALLOW_HALF_CLOSURE))
            {
                value = IsAllowHalfClosure();
            }
            else if (ReferenceEquals(option, ChannelOption.SO_SNDLOWAT))
            {
                value = GetSndLowAt();
            }
            else if (ReferenceEquals(option, ChannelOption.TCP_NOPUSH))
            {
                value = IsTcpNoPush();
            }
            else
            {
                return base.TryGetValue(option, out value);
            }

            return true;
        }

        if (ReferenceEquals(option, ChannelOption.TCP_FASTOPEN_CONNECT) && IsTcpStream)
        {
            value = Volatile.Read(ref _tcpFastOpenConnect);
            return true;
        }

        if (FindLinuxOption(option) is { } native)
        {
            value = LinuxSocketOptions.GetOptionValue(JavaSocket, option, native.Level, native.Name);
            return true;
        }

        return UnixSocketOptions.TryGetOption(JavaSocket, option, out value) || base.TryGetValue(option, out value);
    }

    protected override bool SetValue(ChannelOption option, object value)
    {
        if (option == ChannelOption.DOMAIN_SOCKET_READ_MODE && JavaSocket.AddressFamily == AddressFamily.Unix)
        {
            SetReadMode((DomainSocketReadMode)value);
            return true;
        }

        /**
         * Set the {@code TCP_MD5SIG} option on the socket. See {@code linux/tcp.h} for more details.
         * Keys can only be set on, not read to prevent a potential leak, as they are confidential.
         * Allowing them being read would mean anyone with access to the channel could get them.
         */
        if (ReferenceEquals(option, ChannelOption.TCP_MD5SIG) && IsLinuxTcp)
        {
            var keys = LazyInitializer.EnsureInitialized(ref _tcpMd5Keys,
                () => new LinuxTcpMd5Keys(JavaSocket, Channel.Parent() is IServerChannel));
            keys.Replace((IReadOnlyDictionary<IPAddress, byte[]>)value);
            return true;
        }

        if (Array.IndexOf(SupportedSocketOptions, option) >= 0)
        {
            if (ReferenceEquals(option, ChannelOption.SO_RCVBUF))
            {
                SetReceiveBufferSize((int)value);
            }
            else if (ReferenceEquals(option, ChannelOption.SO_SNDBUF))
            {
                SetSendBufferSize((int)value);
            }
            else if (ReferenceEquals(option, ChannelOption.TCP_NODELAY))
            {
                SetTcpNoDelay((bool)value);
            }
            else if (ReferenceEquals(option, ChannelOption.SO_KEEPALIVE))
            {
                SetKeepAlive((bool)value);
            }
            else if (ReferenceEquals(option, ChannelOption.SO_REUSEADDR))
            {
                SetReuseAddress((bool)value);
            }
            else if (ReferenceEquals(option, ChannelOption.SO_LINGER))
            {
                SetSoLinger((int)value);
            }
            else if (ReferenceEquals(option, ChannelOption.IP_TOS))
            {
                SetTrafficClass((int)value);
            }
            else if (ReferenceEquals(option, ChannelOption.ALLOW_HALF_CLOSURE))
            {
                SetAllowHalfClosure((bool)value);
            }
            else if (ReferenceEquals(option, ChannelOption.SO_SNDLOWAT))
            {
                SetSndLowAt((int)value);
            }
            else if (ReferenceEquals(option, ChannelOption.TCP_NOPUSH))
            {
                SetTcpNoPush((bool)value);
            }
            else
            {
                return base.SetValue(option, value);
            }

            return true;
        }

        if (ReferenceEquals(option, ChannelOption.TCP_FASTOPEN_CONNECT) && IsTcpStream)
        {
            Volatile.Write(ref _tcpFastOpenConnect, (bool)value);
            return true;
        }

        if (FindLinuxOption(option) is { } native)
        {
            LinuxSocketOptions.SetOptionValue(JavaSocket, native.Level, native.Name, value);
            return true;
        }

        return UnixSocketOptions.TrySetOption(JavaSocket, option, value) || base.SetValue(option, value);
    }

    public int GetSndLowAt()
    {
        return GetBsdOption(UnixSocketOptions.BsdSolSocket, UnixSocketOptions.BsdSoSndLowAt);
    }

    public void SetSndLowAt(int sndLowAt)
    {
        SetBsdOption(UnixSocketOptions.BsdSolSocket, UnixSocketOptions.BsdSoSndLowAt, sndLowAt);
    }

    public bool IsTcpNoPush()
    {
        return GetBsdOption((int)SocketOptionLevel.Tcp, UnixSocketOptions.BsdTcpNoPush) != 0;
    }

    public void SetTcpNoPush(bool tcpNoPush)
    {
        SetBsdOption((int)SocketOptionLevel.Tcp, UnixSocketOptions.BsdTcpNoPush, tcpNoPush ? 1 : 0);
    }

    private int GetBsdOption(int level, int name)
    {
        if (!IsBsdTcp)
        {
            throw new PlatformNotSupportedException("Requires a BSD TCP socket.");
        }

        try
        {
            return UnixSocketOptions.GetInt(JavaSocket, level, name);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    private void SetBsdOption(int level, int name, int value)
    {
        if (!IsBsdTcp)
        {
            throw new PlatformNotSupportedException("Requires a BSD TCP socket.");
        }

        try
        {
            UnixSocketOptions.SetInt(JavaSocket, level, name, value);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public int GetReceiveBufferSize()
    {
        try
        {
            return JavaSocket.ReceiveBufferSize;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public int GetSendBufferSize()
    {
        try
        {
            return JavaSocket.SendBufferSize;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public int GetSoLinger()
    {
        try
        {
            LingerOption linger = JavaSocket.LingerState;
            return linger.Enabled ? linger.LingerTime : -1;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public int GetTrafficClass()
    {
        try
        {
            if (UnixSocketOptions.IPv6TrafficClassOption(JavaSocket) is int option)
            {
                return UnixSocketOptions.GetInt(JavaSocket, (int)SocketOptionLevel.IPv6, option);
            }

            return (int)JavaSocket.GetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public bool IsKeepAlive()
    {
        try
        {
            return (int)JavaSocket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive) != 0;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public bool IsReuseAddress()
    {
        try
        {
            return (int)JavaSocket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress) != 0;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public bool IsTcpNoDelay()
    {
        try
        {
            return JavaSocket.NoDelay;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }
    }

    public virtual ISocketChannelConfig SetKeepAlive(bool keepAlive)
    {
        try
        {
            JavaSocket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, keepAlive);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    // CLR: OpenJDK java.net.Socket.setPerformancePreferences has an empty body ("Not implemented yet")
    // and sun.nio.ch.SocketAdaptor does not override it, so the source call never reaches the OS.
    // The CLR Socket has no counterpart; this keeps the source's observable no-op.
    // https://github.com/openjdk/jdk/blob/master/src/java.base/share/classes/java/net/Socket.java
    public virtual ISocketChannelConfig SetPerformancePreferences(
            int connectionTime, int latency, int bandwidth)
    {
        return this;
    }

    public virtual ISocketChannelConfig SetReceiveBufferSize(int receiveBufferSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(receiveBufferSize);

        try
        {
            JavaSocket.ReceiveBufferSize = receiveBufferSize;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    public virtual ISocketChannelConfig SetReuseAddress(bool reuseAddress)
    {
        try
        {
            JavaSocket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, reuseAddress);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    public virtual ISocketChannelConfig SetSendBufferSize(int sendBufferSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sendBufferSize);

        try
        {
            JavaSocket.SendBufferSize = sendBufferSize;

            if (Channel is AbstractNioByteChannel stream)
            {
                stream.CalculateMaxBytesPerGatheringWrite();
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    public virtual ISocketChannelConfig SetSoLinger(int soLinger)
    {
        try
        {
            // java.net.Socket disables negative linger and clamps enabled linger to an unsigned short.
            JavaSocket.LingerState = new LingerOption(soLinger >= 0, Math.Clamp(soLinger, 0, ushort.MaxValue));
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    public virtual ISocketChannelConfig SetTcpNoDelay(bool tcpNoDelay)
    {
        try
        {
            JavaSocket.NoDelay = tcpNoDelay;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    // An IPv6 Linux socket sets IPV6_TCLASS, and also IP_TOS when it carries IPv4-mapped peers.
    public virtual ISocketChannelConfig SetTrafficClass(int trafficClass)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trafficClass);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trafficClass, 255);

        try
        {
            if (UnixSocketOptions.IPv6TrafficClassOption(JavaSocket) is int option)
            {
                UnixSocketOptions.SetInt(JavaSocket, (int)SocketOptionLevel.IPv6, option, trafficClass);

                if (OperatingSystem.IsLinux() && JavaSocket.DualMode)
                {
                    JavaSocket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, trafficClass);
                }
            }
            else
            {
                JavaSocket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, trafficClass);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new ChannelException(e);
        }

        return this;
    }

    public bool IsAllowHalfClosure()
    {
        return _allowHalfClosure;
    }

    public virtual IDuplexChannelConfig SetAllowHalfClosure(bool allowHalfClosure)
    {
        _allowHalfClosure = allowHalfClosure;
        return this;
    }

    private (int Level, int Name)? FindLinuxOption(ChannelOption option)
    {
        foreach (var candidate in LinuxOptions)
        {
            if (ReferenceEquals(option, candidate.Option))
            {
                return (candidate.Level, candidate.Name);
            }
        }

        return null;
    }
}
