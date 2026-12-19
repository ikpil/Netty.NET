/*
 * Copyright 2019 The Netty Project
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
using System.Runtime.InteropServices;

namespace Netty.NET.Resolver.Dns.MacOS;

internal static class NativeDns
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const byte AfInet = 2;
    private const byte AfInet6 = 30;

    // dnsinfo.h packs both structures on four-byte boundaries, even on 64-bit macOS.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct DnsConfig
    {
        public int ResolverCount;
        public IntPtr Resolvers;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Resolver
    {
        public IntPtr Domain;
        public int NameserverCount;
        public IntPtr Nameservers;
        public ushort Port;
        public int SearchCount;
        public IntPtr Searches;
        public int SortAddressCount;
        public IntPtr SortAddresses;
        public IntPtr Options;
        public int Timeout;
        public int SearchOrder;
    }

    [DllImport(LibSystem, EntryPoint = "dns_configuration_copy")]
    private static extern IntPtr DnsConfigurationCopy();

    [DllImport(LibSystem, EntryPoint = "dns_configuration_free")]
    private static extern void DnsConfigurationFree(IntPtr config);

    internal static void LoadNativeLibrary()
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("Only supported on macOS");
        }

        IntPtr library = NativeLibrary.Load(LibSystem);
        try
        {
            NativeLibrary.GetExport(library, "dns_configuration_copy");
            NativeLibrary.GetExport(library, "dns_configuration_free");
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    internal static DnsResolver[] Resolvers()
    {
        IntPtr config = DnsConfigurationCopy();
        if (config == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ReadResolvers(config);
        }
        finally
        {
            DnsConfigurationFree(config);
        }
    }

    private static DnsResolver[] ReadResolvers(IntPtr config)
    {
        DnsConfig snapshot = Marshal.PtrToStructure<DnsConfig>(config);
        var resolvers = new DnsResolver[snapshot.ResolverCount];
        for (int i = 0; i < resolvers.Length; i++)
        {
            IntPtr pointer = Marshal.ReadIntPtr(snapshot.Resolvers, i * IntPtr.Size);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            Resolver resolver = Marshal.PtrToStructure<Resolver>(pointer);
            string domain = Marshal.PtrToStringUTF8(resolver.Domain);
            var nameservers = new IPEndPoint[resolver.NameserverCount];
            for (int a = 0; a < nameservers.Length; a++)
            {
                IntPtr address = Marshal.ReadIntPtr(resolver.Nameservers, a * IntPtr.Size);
                if (address == IntPtr.Zero)
                {
                    return null;
                }

                nameservers[a] = ReadAddress(address);
            }

            var searches = new string[resolver.SearchCount];
            for (int a = 0; a < searches.Length; a++)
            {
                IntPtr search = Marshal.ReadIntPtr(resolver.Searches, a * IntPtr.Size);
                if (search == IntPtr.Zero)
                {
                    return null;
                }

                searches[a] = Marshal.PtrToStringUTF8(search);
            }

            string options = Marshal.PtrToStringUTF8(resolver.Options);
            resolvers[i] = new DnsResolver(domain, nameservers, resolver.Port, searches, options,
                resolver.Timeout, resolver.SearchOrder);
        }

        return resolvers;
    }

    private static IPEndPoint ReadAddress(IntPtr address)
    {
        // Darwin sockaddr starts with a length byte, a family byte and a network-order port.
        int family = Marshal.ReadByte(address, 1);
        int port = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(address, 2));
        if (family == AfInet)
        {
            var bytes = new byte[4];
            Marshal.Copy(address + 4, bytes, 0, bytes.Length);
            return new IPEndPoint(new IPAddress(bytes), port);
        }

        if (family == AfInet6)
        {
            var bytes = new byte[16];
            Marshal.Copy(address + 8, bytes, 0, bytes.Length);
            var ip = new IPAddress(bytes, (uint)Marshal.ReadInt32(address, 24));
            return new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, port);
        }

        throw new NotSupportedException($"Unsupported address family: {family}");
    }
}
