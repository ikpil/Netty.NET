/*
 * Copyright 2020 The Netty Project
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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;

namespace Netty.NET.Resolver.Dns.Tests;

public class DnsServerAddressStreamProvidersTest
{

    [Fact]
    public void TestUseCorrectProvider()
    {
        Assert.Same(DnsServerAddressStreamProviders.UnixDefault(),
                DnsServerAddressStreamProviders.PlatformDefault());
    }

    [Fact(Timeout = 5000)]
    public async Task TestUnixResolverDnsServerAddressStreamProvider_Parse()
    {
        var executor = new DefaultEventExecutor(new DefaultThreadFactory("test"));
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        try
        {
            IDnsServerAddressStreamProvider provider = await executor.SubmitAsync(() =>
            {
                IDnsServerAddressStreamProvider defaultProvider = DnsServerAddressStreamProviders.UnixDefault();

                // Other tests can initialize the default provider before this executor starts.
                if (!OperatingSystem.IsWindows())
                {
                    UnixResolverDnsServerAddressStreamProvider.ParseSilently();
                }

                return defaultProvider;
            }, cancellationToken).WaitAsync(cancellationToken);

            Assert.NotNull(provider);
        }
        finally
        {
            TimeSpan shutdownTimeout = TimeSpan.FromSeconds(5);
            await executor.ShutdownGracefullyAsync(TimeSpan.Zero, shutdownTimeout).WaitAsync(shutdownTimeout);
        }
    }
}
