/*
 * Copyright 2026 The Netty Project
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
using Netty.NET.Transport.Channels;

namespace Netty.NET.Resolver.Dns.Tests;

public class CacheTest
{
    [Theory(Timeout = 10_000)]
    [InlineData("address")]
    [InlineData("negative")]
    public async Task TestEvictWhenExpirationEventLoopTerminates(string value)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Cache<string> cache = new TestCache();
        DefaultEventLoop originalLoop = new DefaultEventLoop();
        DefaultEventLoop replacementLoop = new DefaultEventLoop();

        try
        {
            cache.Cache_("netty.io", value, 86400, originalLoop);
            Assert.Equal(new[] { value }, cache.Get("netty.io"));

            await originalLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(cancellationToken);

            // A cancelled expiration must not leave entries cached indefinitely, even without further lookups.
            Assert.Equal(0, cache.Size());
            Assert.Null(cache.Get("netty.io"));

            cache.Cache_("netty.io", "fresh", 86400, replacementLoop);
            Assert.Equal(new[] { "fresh" }, cache.Get("netty.io"));
        }
        finally
        {
            await Task.WhenAll(originalLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero),
                    replacementLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero));
            cache.Clear();
        }
    }

    [Fact(Timeout = 10_000)]
    public async Task TestReplacingExpirationKeepsEntriesUntilNewEventLoopTerminates()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Cache<string> cache = new TestCache();
        DefaultEventLoop originalLoop = new DefaultEventLoop();
        DefaultEventLoop replacementLoop = new DefaultEventLoop();

        try
        {
            cache.Cache_("netty.io", "first", 86400, originalLoop);
            cache.Cache_("netty.io", "second", 3600, replacementLoop);

            await originalLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(cancellationToken);

            // Cancelling the superseded timer must not evict entries now owned by the shorter timer.
            Assert.Equal(new[] { "first", "second" }, cache.Get("netty.io"));

            await replacementLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(cancellationToken);

            Assert.Equal(0, cache.Size());
            Assert.Null(cache.Get("netty.io"));
        }
        finally
        {
            await Task.WhenAll(originalLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero),
                    replacementLoop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero));
            cache.Clear();
        }
    }

    [Fact(Timeout = 10_000)]
    public async Task TestExpirationCancelledBeforeScheduleReturns()
    {
        Cache<string> cache = new TestCache();
        DefaultEventLoop loop = new ShutdownAfterSchedulingEventLoop(TestContext.Current.CancellationToken);

        try
        {
            cache.Cache_("netty.io", "address", 86400, loop);

            Assert.Equal(0, cache.Size());
            Assert.Null(cache.Get("netty.io"));
        }
        finally
        {
            await loop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
            cache.Clear();
        }
    }

    private sealed class TestCache : Cache<string>
    {
        protected override bool ShouldReplaceAll(string entry)
        {
            return "negative".Equals(entry);
        }

        protected override bool Equals(string entry, string otherEntry)
        {
            return entry.Equals(otherEntry);
        }
    }

    private sealed class ShutdownAfterSchedulingEventLoop : DefaultEventLoop
    {
        private readonly CancellationToken cancellationToken;

        internal ShutdownAfterSchedulingEventLoop(CancellationToken cancellationToken)
        {
            this.cancellationToken = cancellationToken;
        }

        protected override bool BeforeScheduledTaskSubmitted(long deadlineNanos)
        {
            return false;
        }

        protected override bool AfterScheduledTaskSubmitted(long deadlineNanos)
        {
            this.SubmitAsync(() =>
            {
            }, cancellationToken).GetAwaiter().GetResult();

            ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(cancellationToken).GetAwaiter().GetResult();
            return false;
        }
    }
}
