/*
 * Copyright 2014 The Netty Project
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

using System.Collections.Concurrent;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.IpFilter;

/**
 * This class allows one to ensure that at all times for every IP address there is at most one
 * {@link Channel} connected to the server.
 */
// Address removal runs asynchronously after the close task completes. A new connection may be rejected until the
// cleanup runs.
[Sharable]
public class UniqueIpFilter : AbstractRemoteAddressFilter<IPEndPoint>
{
    private readonly ConcurrentDictionary<IPAddress, bool> connected = new ConcurrentDictionary<IPAddress, bool>();

    protected override bool Accept(IChannelHandlerContext ctx, IPEndPoint remoteAddress)
    {
        IPAddress remoteIp = remoteAddress.Address;
        if (!connected.TryAdd(remoteIp, true))
        {
            return false;
        }
        else
        {
            _ = ctx.Channel().CloseFuture().ContinueWith(future => connected.TryRemove(remoteIp, out _),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return true;
        }
    }
}
