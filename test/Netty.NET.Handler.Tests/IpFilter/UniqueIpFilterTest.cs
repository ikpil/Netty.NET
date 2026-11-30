/*
 * Copyright 2018 The Netty Project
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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Handler.IpFilter;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Tests.IpFilter;

// barrier.reset() starts a new generation while no party waits, which Barrier does by itself after each phase, so it
// has no counterpart.
public class UniqueIpFilterTest
{

    [Fact]
    public async Task TestUniqueIpFilterHandler()
    {
        Barrier barrier = new Barrier(2);
        ConcurrentExclusiveSchedulerPair executorService = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2);

        try
        {
            for (int round = 0; round < 10000; round++)
            {
                UniqueIpFilter ipFilter = new UniqueIpFilter();
                Task<EmbeddedChannel> future1 = NewChannelAsync(barrier, executorService, ipFilter);
                Task<EmbeddedChannel> future2 = NewChannelAsync(barrier, executorService, ipFilter);
                EmbeddedChannel ch1 = await future1;
                EmbeddedChannel ch2 = await future2;
                Assert.True(ch1.IsActive() || ch2.IsActive());
                Assert.False(ch1.IsActive() && ch2.IsActive());

                await ch1.CloseAsync(TestContext.Current.CancellationToken);
                await ch2.CloseAsync(TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            executorService.Complete();
        }
    }

    private static Task<EmbeddedChannel> NewChannelAsync(Barrier barrier,
            ConcurrentExclusiveSchedulerPair executorService,
            params IChannelHandler[] handler)
    {
        return Task.Factory.StartNew<EmbeddedChannel>(() =>
        {
            barrier.SignalAndWait();

            return new InetEmbeddedChannel(handler);
        }, CancellationToken.None, TaskCreationOptions.None, executorService.ConcurrentScheduler);
    }

    private sealed class InetEmbeddedChannel : EmbeddedChannel
    {
        internal InetEmbeddedChannel(params IChannelHandler[] handlers) : base(handlers)
        {
        }

        protected override EndPoint RemoteAddress0()
        {
            return IsActive() ? new IPEndPoint(IPAddress.Parse("91.92.93.1"), 5421) : null;
        }
    }

}
