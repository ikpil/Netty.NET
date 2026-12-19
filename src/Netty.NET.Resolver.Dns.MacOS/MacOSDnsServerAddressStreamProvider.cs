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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;

namespace Netty.NET.Resolver.Dns.MacOS;

public sealed class MacOSDnsServerAddressStreamProvider : IDnsServerAddressStreamProvider
{
    private static readonly Exception LoadFailure;
    private static readonly long RefreshInterval = 10 * Stopwatch.Frequency;

    private volatile Dictionary<string, DnsServerAddresses> _currentMappings;
    private long _lastRefresh;

    static MacOSDnsServerAddressStreamProvider()
    {
        try
        {
            NativeDns.LoadNativeLibrary();
        }
        catch (Exception cause)
        {
            LoadFailure = cause;
        }
    }

    public static bool IsAvailable()
    {
        return LoadFailure == null;
    }

    public static void EnsureAvailability()
    {
        if (!IsAvailable())
        {
            throw new DllNotFoundException("failed to load the required native library", LoadFailure);
        }
    }

    public static Exception UnavailabilityCause()
    {
        return LoadFailure;
    }

    public MacOSDnsServerAddressStreamProvider()
    {
        EnsureAvailability();
        _currentMappings = RetrieveCurrentMappings(NativeDns.Resolvers());
        _lastRefresh = Stopwatch.GetTimestamp();
    }

    private static Dictionary<string, DnsServerAddresses> RetrieveCurrentMappings(DnsResolver[] resolvers)
    {
        if (resolvers == null || resolvers.Length == 0)
        {
            return new Dictionary<string, DnsServerAddresses>();
        }

        var resolverMap = new Dictionary<string, DnsServerAddresses>(resolvers.Length);
        // Lower search orders override higher ones. Preserve input order for ties.
        foreach (DnsResolver resolver in resolvers.OrderByDescending(r => r.SearchOrder()))
        {
            if (string.Equals("mdns", resolver.Options(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            IPEndPoint[] servers = resolver.Nameservers();
            if (servers.Length == 0)
            {
                continue;
            }

            string domain = resolver.Domain() ?? string.Empty;
            for (int a = 0; a < servers.Length; a++)
            {
                IPEndPoint address = servers[a];
                if (address.Port == 0)
                {
                    int port = resolver.Port();
                    if (port == 0)
                    {
                        port = 53;
                    }

                    servers[a] = new IPEndPoint(address.Address, port);
                }
            }

            resolverMap[domain] = DnsServerAddresses.Sequential(servers);
        }

        return resolverMap;
    }

    public IDnsServerAddressStream NameServerAddressStream(string hostname)
    {
        long last = Volatile.Read(ref _lastRefresh);
        Dictionary<string, DnsServerAddresses> resolverMap = _currentMappings;
        if (Stopwatch.GetTimestamp() - last > RefreshInterval)
        {
            // Concurrent readers can briefly use the previous configuration.
            if (Interlocked.CompareExchange(ref _lastRefresh, Stopwatch.GetTimestamp(), last) == last)
            {
                resolverMap = _currentMappings = RetrieveCurrentMappings(NativeDns.Resolvers());
            }
        }

        string originalHostname = hostname;
        for (;;)
        {
            int i = hostname.Length == 0 ? -1 : hostname.IndexOf('.', 1);
            if (i < 0 || i == hostname.Length - 1)
            {
                if (resolverMap.TryGetValue(string.Empty, out DnsServerAddresses defaults))
                {
                    return defaults.Stream();
                }

                return DnsServerAddressStreamProviders.UnixDefault().NameServerAddressStream(originalHostname);
            }

            if (resolverMap.TryGetValue(hostname, out DnsServerAddresses addresses))
            {
                return addresses.Stream();
            }

            hostname = hostname.Substring(i + 1);
        }
    }
}
