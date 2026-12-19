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

using System.Net;

namespace Netty.NET.Resolver.Dns.MacOS;

internal sealed class DnsResolver
{
    private readonly string _domain;
    private readonly IPEndPoint[] _nameservers;
    private readonly int _port;
    private readonly string[] _searches;
    private readonly string _options;
    private readonly int _timeout;
    private readonly int _searchOrder;

    internal DnsResolver(string domain, IPEndPoint[] nameservers, int port, string[] searches,
        string options, int timeout, int searchOrder)
    {
        _domain = domain;
        _nameservers = nameservers ?? [];
        _port = port;
        _searches = searches;
        _options = options;
        _timeout = timeout;
        _searchOrder = searchOrder;
    }

    internal string Domain()
    {
        return _domain;
    }

    internal IPEndPoint[] Nameservers()
    {
        return _nameservers;
    }

    internal int Port()
    {
        return _port;
    }

    internal string[] Searches()
    {
        return _searches;
    }

    internal string Options()
    {
        return _options;
    }

    internal int Timeout()
    {
        return _timeout;
    }

    internal int SearchOrder()
    {
        return _searchOrder;
    }
}
