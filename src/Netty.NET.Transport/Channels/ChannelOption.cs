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
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Channels;

/**
 * A {@link ChannelOption} allows to configure a {@link ChannelConfig} in a type-safe
 * way. Which {@link ChannelOption} is supported depends on the actual implementation
 * of {@link ChannelConfig} and may depend on the nature of the transport it belongs
 * to.
 *
 * @param <T>   the type of the value which is valid for the {@link ChannelOption}
 */
public abstract class ChannelOption : AbstractConstant<ChannelOption>
{
    internal abstract void ValidateValue(object value);
    private static readonly ConcurrentDictionary<string, ChannelOption> Pool = new();
    private static int _nextId;
    protected ChannelOption(int id, string name) : base(id, name)
    {
    }

    internal static int NextId()
    {
        return Interlocked.Increment(ref _nextId);
    }

    /**
     * Returns the {@link ChannelOption} of the specified name.
     */
    public static ChannelOption<T> ValueOf<T>(string name)
    {
        ObjectUtil.CheckNonEmpty(name, nameof(name));

        var option = Pool.GetOrAdd(name, n => new ChannelOption<T>(NextId(), n));
        return option as ChannelOption<T> ?? throw new ArgumentException("Option is already registered with a different value type.", nameof(name));
    }

    /**
     * Shortcut of {@link #valueOf(String) valueOf(firstNameComponent.getName() + "#" + secondNameComponent)}.
     */
    public static ChannelOption<T> ValueOf<T>(Type firstNameComponent, string secondNameComponent)
    {
        ArgumentNullException.ThrowIfNull(firstNameComponent);
        ArgumentNullException.ThrowIfNull(secondNameComponent);

        string name = firstNameComponent.FullName ?? throw new ArgumentException("A named CLR type is required.", nameof(firstNameComponent));
        return ValueOf<T>(name + '#' + secondNameComponent);
    }

    /**
     * Returns {@code true} if a {@link ChannelOption} exists for the given {@code name}.
     */
    public static bool Exists(string name)
    {
        return Pool.ContainsKey(ObjectUtil.CheckNonEmpty(name, nameof(name)));
    }

    /**
     * Creates a new {@link ChannelOption} for the given {@code name} or fail with an
     * {@link IllegalArgumentException} if a {@link ChannelOption} for the given {@code name} exists.
     *
     * @deprecated use {@link #valueOf(String)}.
     */
    [Obsolete("Use ValueOf<T>.")]
    public static ChannelOption<T> NewInstance<T>(string name)
    {
        ObjectUtil.CheckNonEmpty(name, nameof(name));

        var option = new ChannelOption<T>(NextId(), name);
        if (!Pool.TryAdd(name, option))
        {
            throw new ArgumentException("Option name is already in use.", nameof(name));
        }

        return option;
    }
    public static readonly ChannelOption<IByteBufAllocator> ALLOCATOR = ValueOf<IByteBufAllocator>("ALLOCATOR");

    public static readonly ChannelOption<IRecvByteBufAllocator> RECVBUF_ALLOCATOR = ValueOf<IRecvByteBufAllocator>("RECVBUF_ALLOCATOR");

    /**
     * @deprecated use {@link #RECVBUF_ALLOCATOR}.
     */
    [Obsolete]
    public static readonly ChannelOption<IRecvByteBufAllocator> RCVBUF_ALLOCATOR = RECVBUF_ALLOCATOR;

    public static readonly ChannelOption<IMessageSizeEstimator> MESSAGE_SIZE_ESTIMATOR = ValueOf<IMessageSizeEstimator>("MESSAGE_SIZE_ESTIMATOR");

    public static readonly ChannelOption<int> CONNECT_TIMEOUT_MILLIS = ValueOf<int>("CONNECT_TIMEOUT_MILLIS");
    /**
     * @deprecated Use {@link MaxMessagesRecvByteBufAllocator}
     * and {@link MaxMessagesRecvByteBufAllocator#maxMessagesPerRead(int)}.
     */
    [Obsolete]
    public static readonly ChannelOption<int> MAX_MESSAGES_PER_READ = ValueOf<int>("MAX_MESSAGES_PER_READ");
    public static readonly ChannelOption<int> MAX_MESSAGES_PER_WRITE = ValueOf<int>("MAX_MESSAGES_PER_WRITE");

    public static readonly ChannelOption<int> WRITE_SPIN_COUNT = ValueOf<int>("WRITE_SPIN_COUNT");
    /**
     * @deprecated Use {@link #WRITE_BUFFER_WATER_MARK}
     */
    [Obsolete]
    public static readonly ChannelOption<int> WRITE_BUFFER_HIGH_WATER_MARK = ValueOf<int>("WRITE_BUFFER_HIGH_WATER_MARK");
    /**
     * @deprecated Use {@link #WRITE_BUFFER_WATER_MARK}
     */
    [Obsolete]
    public static readonly ChannelOption<int> WRITE_BUFFER_LOW_WATER_MARK = ValueOf<int>("WRITE_BUFFER_LOW_WATER_MARK");
    public static readonly ChannelOption<WriteBufferWaterMark> WRITE_BUFFER_WATER_MARK =
            ValueOf<WriteBufferWaterMark>("WRITE_BUFFER_WATER_MARK");

    public static readonly ChannelOption<bool> ALLOW_HALF_CLOSURE = ValueOf<bool>("ALLOW_HALF_CLOSURE");
    public static readonly ChannelOption<bool> AUTO_READ = ValueOf<bool>("AUTO_READ");

    /**
     * If {@code true} then the {@link Channel} is closed automatically and immediately on write failure.
     * The default value is {@code true}.
     */
    public static readonly ChannelOption<bool> AUTO_CLOSE = ValueOf<bool>("AUTO_CLOSE");

    public static readonly ChannelOption<bool> SO_BROADCAST = ValueOf<bool>("SO_BROADCAST");
    public static readonly ChannelOption<bool> SO_KEEPALIVE = ValueOf<bool>("SO_KEEPALIVE");
    public static readonly ChannelOption<int> SO_SNDBUF = ValueOf<int>("SO_SNDBUF");
    public static readonly ChannelOption<int> SO_RCVBUF = ValueOf<int>("SO_RCVBUF");
    public static readonly ChannelOption<bool> SO_REUSEADDR = ValueOf<bool>("SO_REUSEADDR");
    /// <summary>Allows Linux sockets to share a bound endpoint. Set on each socket before binding.</summary>
    public static readonly ChannelOption<bool> SO_REUSEPORT = ValueOf<bool>("SO_REUSEPORT");
    public static readonly ChannelOption<AcceptFilter> SO_ACCEPTFILTER = ValueOf<AcceptFilter>("SO_ACCEPTFILTER");
    public static readonly ChannelOption<int> SO_LINGER = ValueOf<int>("SO_LINGER");
    public static readonly ChannelOption<int> SO_BACKLOG = ValueOf<int>("SO_BACKLOG");
    public static readonly ChannelOption<int> SO_TIMEOUT = ValueOf<int>("SO_TIMEOUT");

    public static readonly ChannelOption<int> IP_TOS = ValueOf<int>("IP_TOS");
    public static readonly ChannelOption<IPAddress> IP_MULTICAST_ADDR = ValueOf<IPAddress>("IP_MULTICAST_ADDR");
    public static readonly ChannelOption<NetworkInterface> IP_MULTICAST_IF = ValueOf<NetworkInterface>("IP_MULTICAST_IF");
    public static readonly ChannelOption<int> IP_MULTICAST_TTL = ValueOf<int>("IP_MULTICAST_TTL");
    public static readonly ChannelOption<bool> IP_MULTICAST_LOOP_DISABLED = ValueOf<bool>("IP_MULTICAST_LOOP_DISABLED");

    /// <summary>
    /// Enables Linux UDP receive offload. Set this before the first channel registration and configure
    /// a receive buffer large enough for an entire aggregate.
    /// </summary>
    public static readonly ChannelOption<bool> UDP_GRO = ValueOf<bool>("UDP_GRO");

    /// <summary>Sets the Linux UDP scattering slot size. Zero disables scattering. Set this before registration.</summary>
    public static readonly ChannelOption<int> UDP_MAX_DATAGRAM_PAYLOAD_SIZE = ValueOf<int>("UDP_MAX_DATAGRAM_PAYLOAD_SIZE");

    /// <summary>Enables Linux IPv4 original destination metadata. Set this before channel registration.</summary>
    public static readonly ChannelOption<bool> IP_RECVORIGDSTADDR = ValueOf<bool>("IP_RECVORIGDSTADDR");

    /// <summary>Allows binding a Linux TCP listener or UDP socket to a nonlocal IPv4 address.</summary>
    public static readonly ChannelOption<bool> IP_FREEBIND = ValueOf<bool>("IP_FREEBIND");

    /**
     * Set the IP_BIND_ADDRESS_NO_PORT option on the underlying Channel.
     *
     * Be aware this method needs be called before {@link EpollSocketChannel#bind(java.net.SocketAddress)} to have
     * any affect.
     */
    /// <summary>Delays Linux TCP source-port allocation. Set this before binding to port zero.</summary>
    public static readonly ChannelOption<bool> IP_BIND_ADDRESS_NO_PORT = ValueOf<bool>("IP_BIND_ADDRESS_NO_PORT");

    public static readonly ChannelOption<bool> TCP_NODELAY = ValueOf<bool>("TCP_NODELAY");
    public static readonly ChannelOption<int> TCP_DEFER_ACCEPT = ValueOf<int>("TCP_DEFER_ACCEPT");
    public static readonly ChannelOption<DomainSocketReadMode> DOMAIN_SOCKET_READ_MODE =
        ValueOf<DomainSocketReadMode>("DOMAIN_SOCKET_READ_MODE");
    public static readonly ChannelOption<int> SO_SNDLOWAT = ValueOf<int>("SO_SNDLOWAT");
    public static readonly ChannelOption<bool> TCP_NOPUSH = ValueOf<bool>("TCP_NOPUSH");
    public static readonly ChannelOption<bool> TCP_CORK = ValueOf<bool>("TCP_CORK");
    public static readonly ChannelOption<bool> TCP_QUICKACK = ValueOf<bool>("TCP_QUICKACK");
    public static readonly ChannelOption<long> TCP_NOTSENT_LOWAT = ValueOf<long>("TCP_NOTSENT_LOWAT");

    /// <summary>Replaces the peer keys for Linux TCP MD5 authentication. This option is write-only.</summary>
    public static readonly ChannelOption<IReadOnlyDictionary<IPAddress, byte[]>> TCP_MD5SIG =
        ValueOf<IReadOnlyDictionary<IPAddress, byte[]>>("TCP_MD5SIG");
    /**
     * Client-side TCP FastOpen. Sending data with the initial TCP handshake.
     */
    public static readonly ChannelOption<bool> TCP_FASTOPEN_CONNECT = ValueOf<bool>("TCP_FASTOPEN_CONNECT");

    /**
     * Server-side TCP FastOpen. Configures the maximum number of outstanding (waiting to be accepted) TFO connections.
     */
    public static readonly ChannelOption<int> TCP_FASTOPEN = ValueOf<int>(typeof(ChannelOption), "TCP_FASTOPEN");

    [Obsolete]
    public static readonly ChannelOption<bool> DATAGRAM_CHANNEL_ACTIVE_ON_REGISTRATION =
            ValueOf<bool>("DATAGRAM_CHANNEL_ACTIVE_ON_REGISTRATION");

    public static readonly ChannelOption<bool> SINGLE_EVENTEXECUTOR_PER_GROUP =
            ValueOf<bool>("SINGLE_EVENTEXECUTOR_PER_GROUP");


}

public class ChannelOption<T> : ChannelOption
{
    internal override void ValidateValue(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is not T typed)
        {
            throw new ArgumentException("Invalid option value type.", nameof(value));
        }

        Validate(typed);
    }

    /**
     * Creates a new {@link ChannelOption} with the specified unique {@code name}.
     */
    internal ChannelOption(int id, string name) : base(id, name)
    {
    }

    [Obsolete("Use ChannelOption.ValueOf<T>.")]
    protected ChannelOption(string name) : this(NextId(), name)
    {
    }

    public static ChannelOption<T> ValueOf(string name)
    {
        return ChannelOption.ValueOf<T>(name);
    }

    public static ChannelOption<T> ValueOf(Type firstNameComponent, string secondNameComponent)
    {
        return ChannelOption.ValueOf<T>(firstNameComponent, secondNameComponent);
    }

    [Obsolete("Use ValueOf.")]
    public static ChannelOption<T> NewInstance(string name)
    {
        return ChannelOption.NewInstance<T>(name);
    }

    /**
     * Validate the value which is set for the {@link ChannelOption}. Sub-classes
     * may override this for special checks.
     */
    public virtual void Validate(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
    }
}
