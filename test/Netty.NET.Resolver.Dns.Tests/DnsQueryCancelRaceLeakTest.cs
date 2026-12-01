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
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Codec.Dns;
using Netty.NET.Resolver.Dns.Tests.ApacheDs;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;
using DnsResponseCode = Netty.NET.Handler.Codec.Dns.DnsResponseCode;

namespace Netty.NET.Resolver.Dns.Tests;

public class DnsQueryCancelRaceLeakTest
{
    private const string HOSTNAME = "netty.io";
    private static readonly TimeSpan WAIT_LIMIT = TimeSpan.FromSeconds(10);

    [Fact(Timeout = 30_000)]
    public async Task AsyncQueryReleasesResponseExactlyOnceWhenCancelledAfterSuccess()
    {
        var server = new TestDnsServer(new TestDnsServer.MapRecordStoreA(new HashSet<string> { HOSTNAME }));
        await using var fixture = new QueryFixture(server, DnsNameResolverChannelStrategy.ChannelPerResolution, 0);
        CancellationToken testCancellation = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        using var unpark = new ManualResetEventSlim();
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task parking = fixture.Loop.SubmitAsync(() =>
        {
            parked.SetResult();
            unpark.Wait(WAIT_LIMIT, testCancellation);
        }, testCancellation);

        Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> query = null;
        try
        {
            await parked.Task.WaitAsync(WAIT_LIMIT, testCancellation);
            query = fixture.Query(cancellation.Token);
            // The channel cannot register before the event loop resumes.
            Assert.False(query.IsCompleted);
        }
        finally
        {
            unpark.Set();
            await parking.WaitAsync(WAIT_LIMIT, testCancellation);
        }

        IAddressedEnvelope<IDnsResponse, IPEndPoint> response = await query.WaitAsync(WAIT_LIMIT, testCancellation);
        bool released;
        try
        {
            // CancellationToken is the caller's cancellation entry point for the returned Task.
            cancellation.Cancel();
            Assert.True(query.IsCompletedSuccessfully);
            Assert.Same(response, await query);
            Assert.Equal(DnsResponseCode.NOERROR, response.Content().Code());
            Assert.Equal(1, response.Content().Count(DnsSection.ANSWER));
            Assert.Equal(1, response.RefCnt());
        }
        finally
        {
            released = response.RefCnt() > 0 && response.Release();
        }

        Assert.True(released);
        Assert.Equal(0, response.RefCnt());
    }

    [Theory(Timeout = 30_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConsolidatedQueryReleasesResponseWhenACallerIsCancelledBeforeResponse(bool cancelOwner)
    {
        using var store = new GatedRecordStore();
        var server = new TestDnsServer(store);
        await using var fixture = new QueryFixture(server, DnsNameResolverChannelStrategy.ChannelPerResolver, 2);
        CancellationToken testCancellation = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> owner = null;
        Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> waiter = null;

        try
        {
            await fixture.Loop.SubmitAsync(() =>
            {
                owner = fixture.Query(cancelOwner ? cancellation.Token : testCancellation);
                waiter = fixture.Query(cancelOwner ? testCancellation : cancellation.Token);
            }, testCancellation).WaitAsync(WAIT_LIMIT, testCancellation);

            await store.Reached.Task.WaitAsync(WAIT_LIMIT, testCancellation);
            await fixture.FenceAsync(testCancellation);

            Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> cancelled = cancelOwner ? owner : waiter;
            Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> live = cancelOwner ? waiter : owner;
            Assert.False(cancelled.IsCompleted);
            cancellation.Cancel();
            Assert.True(cancelled.IsCanceled);
            store.AllowResponse.Set();

            IAddressedEnvelope<IDnsResponse, IPEndPoint> response = await live.WaitAsync(WAIT_LIMIT, testCancellation);
            bool released;
            try
            {
                await fixture.FenceAsync(testCancellation);
                Assert.True(live.IsCompletedSuccessfully);
                Assert.True(cancelled.IsCanceled);
                Assert.Equal(1, store.Calls);
                Assert.Equal(DnsResponseCode.NOERROR, response.Content().Code());
                Assert.Equal(1, response.RefCnt());
            }
            finally
            {
                released = response.RefCnt() > 0 && response.Release();
            }

            Assert.True(released);
            Assert.Equal(0, response.RefCnt());
        }
        finally
        {
            store.AllowResponse.Set();
        }
    }

    private sealed class QueryFixture : IAsyncDisposable
    {
        private readonly TestDnsServer server;
        private readonly MultiThreadIoEventLoopGroup group = new(1, NioIoHandler.NewFactory());
        private readonly DnsNameResolver resolver;
        private readonly IPEndPoint address;
        internal IEventLoop Loop { get; }

        internal QueryFixture(TestDnsServer server, DnsNameResolverChannelStrategy strategy, int consolidateCacheSize)
        {
            this.server = server;
            try
            {
                server.Start();
                address = server.LocalAddress();
                Loop = group.Next();
                resolver = new DnsNameResolverBuilder(Loop)
                    .DatagramChannelType(typeof(NioDatagramChannel))
                    .DatagramChannelStrategy(strategy)
                    .OptResourceEnabled(false)
                    .QueryTimeoutMillis(5000)
                    .ConsolidateCacheSize(consolidateCacheSize)
                    .NameServerProvider(new SingletonDnsServerAddressStreamProvider(address))
                    .Build();
            }
            catch
            {
                server.Stop();
                _ = group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
                throw;
            }
        }

        internal Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> Query(CancellationToken cancellationToken)
        {
            return resolver.QueryAsync(address, new DefaultDnsQuestion(HOSTNAME, DnsRecordType.A), cancellationToken);
        }

        internal Task FenceAsync(CancellationToken cancellationToken)
        {
            return Loop.SubmitAsync(static () => { }, cancellationToken).WaitAsync(WAIT_LIMIT, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            resolver.Dispose();
            server.Stop();
            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(WAIT_LIMIT);
        }
    }

    private sealed class GatedRecordStore : IRecordStore, IDisposable
    {
        private int calls;
        internal int Calls => Volatile.Read(ref calls);
        internal readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim AllowResponse = new();

        public ISet<IResourceRecord> GetRecords(QuestionRecord question)
        {
            Interlocked.Increment(ref calls);
            Reached.TrySetResult();
            if (!AllowResponse.Wait(WAIT_LIMIT))
            {
                throw new TimeoutException("The test did not allow the DNS response.");
            }

            return new HashSet<IResourceRecord> { TestDnsServer.NewARecord(question.GetDomainName(), "10.0.0.1") };
        }

        public void Dispose()
        {
            AllowResponse.Dispose();
        }
    }
}
