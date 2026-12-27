/*
 * Copyright 2013 The Netty Project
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
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Netty.NET.Transport.Channels.Udt.Nio;

internal sealed class SocketUdt : SafeHandleMinusOneIsInvalid
{
    private const string Library = "netty_udt";
    private static readonly Lazy<bool> Available = new(Initialize);

    private SocketUdt(int id) : base(true)
    {
        SetHandle(Check(id));
    }

    internal int Id => (int)handle;

    internal static bool IsAvailable()
    {
        return Available.Value;
    }

    private static bool Initialize()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            return Startup() == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    internal static SocketUdt Open(TypeUdt type, KindUdt kind)
    {
        if (!IsAvailable())
        {
            throw new PlatformNotSupportedException("The native UDT 4 provider is unavailable.");
        }

        return new SocketUdt(OpenSocket((int)type, kind == KindUdt.Rendezvous ? 1 : 0));
    }

    internal SocketUdt Accept()
    {
        int id = AcceptSocket(this);
        return id == -1 ? null : new SocketUdt(id);
    }

    internal static int Check(int value)
    {
        if (value < 0)
        {
            throw new IOException($"UDT operation failed with error {-value}.");
        }

        return value;
    }

    internal IPEndPoint Address(bool peer)
    {
        var address = new SocketAddress(AddressFamily.InterNetwork, 16);
        var bytes = new byte[address.Size];
        if (GetAddress(this, peer ? 1 : 0, bytes) < 0)
        {
            return null;
        }

        bytes.CopyTo(address.Buffer.Span);
        return (IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(address);
    }

    internal static byte[] Serialize(EndPoint address)
    {
        if (address is not IPEndPoint { AddressFamily: AddressFamily.InterNetwork } endpoint)
        {
            throw new NotSupportedException("The Linux UDT provider requires an IPv4 endpoint.");
        }

        return endpoint.Serialize().Buffer.ToArray();
    }

    protected override bool ReleaseHandle()
    {
        CloseSocket(Id);
        return true;
    }

    [DllImport(Library, EntryPoint = "netty_udt_startup")]
    private static extern int Startup();

    [DllImport(Library, EntryPoint = "netty_udt_open")]
    private static extern int OpenSocket(int message, int rendezvous);

    [DllImport(Library, EntryPoint = "netty_udt_close")]
    private static extern void CloseSocket(int id);

    [DllImport(Library, EntryPoint = "netty_udt_bind")]
    internal static extern int Bind(SocketUdt socket, byte[] address);

    [DllImport(Library, EntryPoint = "netty_udt_address")]
    private static extern int GetAddress(SocketUdt socket, int peer, [Out] byte[] address);

    [DllImport(Library, EntryPoint = "netty_udt_connect")]
    internal static extern int Connect(SocketUdt socket, byte[] address);

    [DllImport(Library, EntryPoint = "netty_udt_active")]
    internal static extern int Active(SocketUdt socket);

    [DllImport(Library, EntryPoint = "netty_udt_listen")]
    internal static extern int Listen(SocketUdt socket, int backlog);

    [DllImport(Library, EntryPoint = "netty_udt_accept")]
    private static extern int AcceptSocket(SocketUdt socket);

    [DllImport(Library, EntryPoint = "netty_udt_broken")]
    internal static extern int IsBroken(SocketUdt socket);

    [DllImport(Library, EntryPoint = "netty_udt_send")]
    internal static extern int Send(SocketUdt socket, int message, byte[] bytes, int size);

    [DllImport(Library, EntryPoint = "netty_udt_recv")]
    internal static extern int Receive(SocketUdt socket, int message, [Out] byte[] bytes, int size);

    [DllImport(Library, EntryPoint = "netty_udt_poller")]
    internal static extern int Poller();

    [DllImport(Library, EntryPoint = "netty_udt_release")]
    internal static extern void Release(int poller);

    [DllImport(Library, EntryPoint = "netty_udt_interest")]
    internal static extern int Interest(int poller, int id, int ops);

    [DllImport(Library, EntryPoint = "netty_udt_wait")]
    internal static extern int Wait(int poller, [Out] int[] read, ref int readers, [Out] int[] write,
            ref int writers, int millis);
}
