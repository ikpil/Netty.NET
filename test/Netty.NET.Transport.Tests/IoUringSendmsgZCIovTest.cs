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
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;
using static Netty.NET.Transport.Tests.IoUringRefCntZeroAwaiter;

namespace Netty.NET.Transport.Tests;

public class IoUringSendmsgZCIovTest(IoUringSendmsgZCIovTest.Groups groups)
    : IClassFixture<IoUringSendmsgZCIovTest.Groups>
{
    // Netty starts shutdown without waiting for each group's quiet period.
    public sealed class Groups : IAsyncDisposable
    {
        private readonly List<Task> _shutdowns = new();

        internal void Shutdown(IEventLoopGroup group)
        {
            _shutdowns.Add(group.ShutdownGracefullyAsync());
        }

        public async ValueTask DisposeAsync()
        {
            await Task.WhenAll(_shutdowns);
        }
    }

    private const int SENDMSG_ZC_COUNT = 2 * Native.MAX_SKB_FRAGS;
    private const int THRESHOLD = 1024;

    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsSendmsgZcSupported(), "SENDMSG_ZC unavailable.");
    }

    [Fact(Timeout = 30000)]
    public async Task TestSendmsgZcPollutesNextWritev()
    {
        LoadJNI();
        var recorded = new Recorded();
        var group = new MultiThreadIoEventLoopGroup(1, recorded);
        try
        {
            await PrepChannels(group, TestContext.Current.CancellationToken);
            Assert.Equal(2, recorded.Ops.Count);
            Assert.Equal(SENDMSG_ZC_COUNT, recorded.IovLengths[0].Length);
            Assert.Equal(2, recorded.IovLengths[1].Length);
        }
        finally
        {
            groups.Shutdown(group);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task TestSmallBuffersBetweenLargeOnesAreMerged()
    {
        LoadJNI();
        var recorded = await WriteAndVerify(THRESHOLD, null, TestContext.Current.CancellationToken,
                Messages(16, 32, 2048, 64, 4096, 8));

        Assert.Single(recorded.Ops);
        Assert.Equal(Native.IORING_OP_SENDMSG_ZC, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 48, 2048, 64, 4096, 8 }, recorded.IovLengths[0]);
    }

    [Fact(Timeout = 30000)]
    public async Task TestCompositeIsSplitIntoSmallAndLargeComponents()
    {
        LoadJNI();
        var recorded = await WriteAndVerify(THRESHOLD, null, TestContext.Current.CancellationToken,
                Messages(true, 16, 2048, 32, 4096));

        Assert.Single(recorded.Ops);
        Assert.Equal(Native.IORING_OP_SENDMSG_ZC, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 16, 2048, 32, 4096 }, recorded.IovLengths[0]);
    }

    [Fact(Timeout = 30000)]
    public async Task TestAllSmallBuffersUseWritev()
    {
        LoadJNI();
        var recorded = await WriteAndVerify(THRESHOLD, null, TestContext.Current.CancellationToken,
                Messages(16, 32, 64));

        Assert.Single(recorded.Ops);
        Assert.Equal(Native.IORING_OP_WRITEV, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 16, 32, 64 }, recorded.IovLengths[0]);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSmallBuffersBeforeLargeBufferExceedMergedCapacityUseWritev(bool composite)
    {
        LoadJNI();
        const int small = 16 * 1024;
        var allocator = new FailingDirectByteBufAllocator();
        var recorded = await WriteAndVerify(32 * 1024, allocator, TestContext.Current.CancellationToken,
                Messages(composite, small, small, small, small, small, 64 * 1024));

        Assert.Equal(Native.IORING_OP_WRITEV, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { small, small, small, small, small, 64 * 1024 }, recorded.IovLengths[0]);
        Assert.Equal(0, allocator.DirectAllocations);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSmallBufferBeforeLargeBufferOnlyPartiallyFitsUseWritev(bool composite)
    {
        LoadJNI();
        const int small = 24 * 1024;
        var allocator = new FailingDirectByteBufAllocator();
        var recorded = await WriteAndVerify(32 * 1024, allocator, TestContext.Current.CancellationToken,
                Messages(composite, small, small, small, 64 * 1024));

        Assert.Equal(Native.IORING_OP_WRITEV, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { small, small, small, 64 * 1024 }, recorded.IovLengths[0]);
        Assert.Equal(0, allocator.DirectAllocations);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSmallBuffersBeforeLargeBufferExactlyFitMergedCapacity(bool composite)
    {
        LoadJNI();
        const int small = 16 * 1024;
        var recorded = await WriteAndVerify(32 * 1024, null, TestContext.Current.CancellationToken,
                Messages(composite, small, small, small, small, 64 * 1024));

        Assert.Equal(Native.IORING_OP_SENDMSG_ZC, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 64 * 1024, 64 * 1024 }, recorded.IovLengths[0]);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSmallBuffersAfterLargeBufferExceedMergedCapacityKeepZeroCopy(bool composite)
    {
        LoadJNI();
        const int small = 16 * 1024;
        var recorded = await WriteAndVerify(32 * 1024, null, TestContext.Current.CancellationToken,
                Messages(composite, 64 * 1024, small, small, small, small, small));

        Assert.Equal(Native.IORING_OP_SENDMSG_ZC, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 64 * 1024, 64 * 1024 }, recorded.IovLengths[0]);
    }

    [Fact(Timeout = 30000)]
    public async Task TestMergedAllocationFailureUsesWritev()
    {
        LoadJNI();
        var allocator = new FailingDirectByteBufAllocator();
        var recorded = await WriteAndVerify(THRESHOLD, allocator, TestContext.Current.CancellationToken,
                Messages(16, 2048, 32));

        Assert.Equal(Native.IORING_OP_WRITEV, recorded.Ops[0].Opcode());
        Assert.Equal(new long[] { 16, 2048, 32 }, recorded.IovLengths[0]);
        Assert.Equal(1, allocator.DirectAllocations);
    }

    private async Task<Recorded> WriteAndVerify(int threshold, IByteBufAllocator allocator,
            CancellationToken token, params ByteBuf[][] batches)
    {
        using var expected = new MemoryStream();
        foreach (var batch in batches)
        {
            foreach (var message in batch)
            {
                expected.Write(ByteBufUtil.GetBytes(message));
            }
        }

        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorded = new Recorded();
        var group = new MultiThreadIoEventLoopGroup(1, recorded);
        try
        {
            var server = await Server(group, new ReceivingHandler(expected.Length, received), token);
            var client = await Connect(group, server, token);
            client.Config().SetOption(IoUringChannelOption.IO_URING_WRITE_ZERO_COPY_THRESHOLD, threshold);
            if (allocator != null)
            {
                client.Config().SetAllocator(allocator);
            }

            client.EventLoop().Execute(() =>
            {
                foreach (var batch in batches)
                {
                    foreach (var message in batch)
                    {
                        _ = client.WriteAsync(message);
                    }

                    client.Flush();
                }
            });

            Assert.Equal(expected.ToArray(), await received.Task.WaitAsync(TimeSpan.FromSeconds(20), token));
            foreach (var batch in batches)
            {
                foreach (var message in batch)
                {
                    Assert.True(await AwaitRefCntZero(client, message, TimeSpan.FromSeconds(5)), "message was not released");
                }
            }

            return recorded;
        }
        finally
        {
            groups.Shutdown(group);
        }
    }

    private static ByteBuf[] Messages(bool composite, params int[] sizes)
    {
        var messages = Messages(sizes);
        return composite ? new ByteBuf[] { Unpooled.CompositeBuffer().AddComponents(messages, true) } : messages;
    }

    private static ByteBuf[] Messages(params int[] sizes)
    {
        var messages = new ByteBuf[sizes.Length];
        for (int i = 0; i < sizes.Length; i++)
        {
            messages[i] = Unpooled.DirectBuffer(sizes[i]);
            for (int j = 0; j < sizes[i]; j++)
            {
                messages[i].WriteByte(i + 1 + j);
            }
        }

        return messages;
    }

    private sealed class ReceivingHandler(long expected, TaskCompletionSource<byte[]> received)
        : SimpleChannelInboundHandler<ByteBuf>
    {
        private readonly MemoryStream _bytes = new();

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            _bytes.Write(ByteBufUtil.GetBytes(msg));
            if (_bytes.Length >= expected)
            {
                received.TrySetResult(_bytes.ToArray());
            }
        }
    }

    private static async Task PrepChannels(MultiThreadIoEventLoopGroup group, CancellationToken token)
    {
        var server = await Server(group, new ChannelInboundHandlerAdapter(), token);
        var sendmsgzcChannel = await Connect(group, server, token);
        sendmsgzcChannel.Config().SetOption(IoUringChannelOption.IO_URING_WRITE_ZERO_COPY_THRESHOLD, 0);
        var writevChannel = await Connect(group, server, token);
        var buffer = Unpooled.DirectBuffer(1024);
        buffer.WriterIndex(1024);
        buffer.Retain(SENDMSG_ZC_COUNT + 2 - 1);

        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sendmsgzcChannel.EventLoop().Execute(() =>
        {
            for (int i = 0; i < SENDMSG_ZC_COUNT; i++)
            {
                _ = sendmsgzcChannel.WriteAsync(buffer);
            }

            for (int i = 0; i < 2; i++)
            {
                _ = writevChannel.WriteAsync(buffer);
            }

            sendmsgzcChannel.Flush();
            writevChannel.Flush();
            prepared.SetResult();
        });

        await prepared.Task.WaitAsync(token);
    }

    private static Task<IChannel> Server(IEventLoopGroup group, IChannelHandler handler, CancellationToken token)
    {
        return new ServerBootstrap().Group(group, group).Channel<IoUringServerSocketChannel>()
                .ChildHandler(handler).BindAsync(0, token);
    }

    private static Task<IChannel> Connect(IEventLoopGroup group, IChannel server, CancellationToken token)
    {
        return new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                .Option(ChannelOption.AUTO_READ, false).Handler(new ChannelInboundHandlerAdapter())
                .ConnectAsync(server.LocalAddress(), token);
    }

    private sealed class FailingDirectByteBufAllocator : AbstractByteBufAllocator
    {
        internal int DirectAllocations;

        protected override ByteBuf NewHeapBuffer(int initialCapacity, int maxCapacity)
        {
            return Unpooled.Buffer(initialCapacity, maxCapacity);
        }

        protected override ByteBuf NewDirectBuffer(int initialCapacity, int maxCapacity)
        {
            Interlocked.Increment(ref DirectAllocations);
            throw new OutOfMemoryException("merged allocation failure");
        }

        public override bool IsDirectBufferPooled()
        {
            return false;
        }
    }

    private sealed class Recorded : IIoHandlerFactory
    {
        internal readonly List<IoUringIoOps> Ops = new();
        internal readonly List<long[]> IovLengths = new();

        public IIoHandler NewHandler(IThreadAwareExecutor executor)
        {
            return new RecordingIoUringIoHandler(this, IoUringIoHandler.NewFactory().NewHandler(executor));
        }
    }

    private sealed class RecordingIoUringIoHandler(Recorded recorded, IIoHandler inner) : IIoHandler
    {
        public void Initialize()
        {
            inner.Initialize();
        }

        public int Run(IIoHandlerContext context)
        {
            return inner.Run(context);
        }

        public void Wakeup()
        {
            inner.Wakeup();
        }

        public void PrepareToDestroy()
        {
            inner.PrepareToDestroy();
        }

        public void Destroy()
        {
            inner.Destroy();
        }

        public bool IsCompatible(Type type)
        {
            return inner.IsCompatible(type);
        }

        public IIoRegistration Register(IIoHandle handle)
        {
            return new RecordingRegistration(recorded, inner.Register(handle));
        }
    }

    private sealed class RecordingRegistration(Recorded recorded, IIoRegistration inner) : IIoRegistration
    {
        public long Submit(IIoOps ops)
        {
            var op = (IoUringIoOps)ops;
            if (op.Opcode() is Native.IORING_OP_SENDMSG_ZC or Native.IORING_OP_WRITEV)
            {
                // Snapshot the iovecs before the kernel can complete the operation.
                nint address = (nint)op.Union2();
                int count = op.Len();
                if (op.Opcode() == Native.IORING_OP_SENDMSG_ZC)
                {
                    var header = Marshal.PtrToStructure<UnixDomainSocket.LinuxMessage>(address);
                    address = header.Iov;
                    count = (int)header.IovLength;
                }

                var lengths = new long[count];
                for (int i = 0; i < count; i++)
                {
                    lengths[i] = Marshal.ReadIntPtr(address, (2 * i + 1) * IntPtr.Size);
                }

                recorded.Ops.Add(op);
                recorded.IovLengths.Add(lengths);
            }

            return inner.Submit(ops);
        }

        public T Attachment<T>()
        {
            return inner.Attachment<T>();
        }

        public bool IsValid()
        {
            return inner.IsValid();
        }

        public bool Cancel()
        {
            return inner.Cancel();
        }
    }
}
