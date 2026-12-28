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
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

public class IoUringSocketFileRegionTest : SocketFileRegionSourceTest
{
    private static readonly int CONFIGURED_CHUNK_SIZE = Math.Clamp(
            SystemPropertyUtil.GetInt("io.netty.iouring.fileRegionChunkSize", 64 * 1024), 1, 16 * 1024 * 1024);
    private const int CHUNKING_REGION_SIZE = 512 * 1024;

    protected override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        return IoUringSocketTestPermutation.INSTANCE.Socket();
    }

    [Fact]
    public async Task TestCustomFileRegionChunking()
    {
        await RunChunking(false);
    }

    [Fact]
    public async Task TestTwoCustomFileRegionsWithChunking()
    {
        await RunChunking(true);
    }

    private async Task RunChunking(bool twoRegions)
    {
        bool exercised = false;
        await Run(TestContext.Current, async (server, client) =>
        {
            exercised |= await TestChunking(server, client, twoRegions);
        });

        Assert.SkipUnless(exercised, "Chunking requires an io_uring client and a chunk smaller than the payload.");
    }

    private static async Task<bool> TestChunking(ServerBootstrap sb, Bootstrap cb, bool twoRegions)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] payload = new byte[CHUNKING_REGION_SIZE + (twoRegions ? 4 * 1024 : 0)];
        Random.Shared.NextBytes(payload);
        var receiver = new ReceivingHandler(payload);
        sb.ChildOption(ChannelOption.AUTO_READ, true).ChildHandler(receiver);
        cb.Option(ChannelOption.AUTO_READ, true).Handler(new DropHandler());

        string firstFile = Path.GetTempFileName();
        string secondFile = null;
        IChannel server = null;
        IChannel client = null;
        FileRegionWrapper firstRegion;
        FileRegionWrapper secondRegion = null;
        try
        {
            File.WriteAllBytes(firstFile, payload.AsSpan(0, CHUNKING_REGION_SIZE));
            if (twoRegions)
            {
                secondFile = Path.GetTempFileName();
                File.WriteAllBytes(secondFile, payload.AsSpan(CHUNKING_REGION_SIZE));
            }

            server = await sb.BindAsync(token);
            client = await cb.ConnectAsync(server.LocalAddress(), token);
            firstRegion = new FileRegionWrapper(new DefaultFileRegion(File.OpenRead(firstFile), 0, CHUNKING_REGION_SIZE));
            if (twoRegions)
            {
                secondRegion = new FileRegionWrapper(new DefaultFileRegion(File.OpenRead(secondFile), 0, 4 * 1024));
                Task firstWrite = client.WriteAsync(firstRegion, token);
                Task secondWrite = client.WriteAndFlushAsync(secondRegion, token);
                await Task.WhenAll(firstWrite, secondWrite);
            }
            else
            {
                await client.WriteAndFlushAsync(firstRegion, token);
            }

            await receiver.AwaitCompletion(token);
        }
        finally
        {
            try
            {
                await Task.WhenAll(client?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                        server?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask);
            }
            finally
            {
                File.Delete(firstFile);
                if (secondFile != null)
                {
                    File.Delete(secondFile);
                }
            }
        }

        Assert.Null(Volatile.Read(ref receiver.exception));
        Assert.Equal(payload.Length, receiver.counter);
        if (twoRegions)
        {
            Assert.True(secondRegion.TransferToCalls() >= 1);
        }

        if (client is not IoUringSocketChannel || CONFIGURED_CHUNK_SIZE >= CHUNKING_REGION_SIZE)
        {
            return false;
        }

        int minCalls = (CHUNKING_REGION_SIZE + CONFIGURED_CHUNK_SIZE - 1) / CONFIGURED_CHUNK_SIZE;
        Assert.True(firstRegion.TransferToCalls() >= minCalls,
                $"Expected at least {minCalls} TransferTo calls, got {firstRegion.TransferToCalls()}.");
        return true;
    }

    private sealed class ReceivingHandler(byte[] expected) : SimpleChannelInboundHandler<ByteBuf>
    {
        internal Exception exception;
        internal volatile int counter;

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf input)
        {
            byte[] actual = new byte[input.ReadableBytes()];
            input.ReadBytes(actual);
            int offset = counter;
            if (offset + actual.Length > expected.Length)
            {
                ExceptionCaught(ctx, new InvalidDataException($"Received more than {expected.Length} bytes"));
                return;
            }

            for (int i = 0; i < actual.Length; i++)
            {
                if (actual[i] != expected[offset + i])
                {
                    ExceptionCaught(ctx, new InvalidDataException($"Byte mismatch at index {offset + i}"));
                    return;
                }
            }

            counter += actual.Length;
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Interlocked.CompareExchange(ref exception, cause, null);
            _ = ctx.CloseAsync(CancellationToken.None);
        }

        internal async Task AwaitCompletion(CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            while (counter < expected.Length && Volatile.Read(ref exception) == null)
            {
                Assert.True(timer.Elapsed < TimeSpan.FromSeconds(30),
                        $"Timed out waiting for {expected.Length} bytes, received {counter}");
                await Task.Delay(50, token);
            }
        }
    }
}
