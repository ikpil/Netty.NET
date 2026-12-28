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
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringDomainSocketReadLoopTest
{
    private const int DATA_LENGTH = 4;

    [Fact(Timeout = 60000)]
    public async Task TestReadLoop()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        List<Completion> expected = ExpectedCompletions();
        var recorder = new CompletionRecorder(expected.Count);
        var group = new MultiThreadIoEventLoopGroup(1, recorder);
        var address = IoUringSocketTestPermutation.NewDomainSocketAddress();
        var token = TestContext.Current.CancellationToken;
        IChannel server = null;
        IChannel client = null;
        try
        {
            server = await new ServerBootstrap().Group(group).Channel<IoUringServerDomainSocketChannel>()
                    .ChildOption(ChannelOption.RECVBUF_ALLOCATOR,
                            new FixedRecvByteBufAllocator(1).MaxMessagesPerRead(DATA_LENGTH + 1))
                    .ChildHandler(new ReadHandler(recorder))
                    .BindAsync(address, token);

            client = await new Bootstrap().Group(group).Channel<IoUringDomainSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter())
                    .ConnectAsync(address, token);

            await client.WriteAndFlushAsync(client.Alloc().Buffer(DATA_LENGTH).WriteZero(DATA_LENGTH), token);
            await recorder.Await(token);

            Assert.Equal(expected, recorder.Completions);
            Assert.Equal(1, recorder.ReadCompleteCount);
        }
        finally
        {
            try
            {
                if (client != null)
                {
                    await client.CloseAsync(CancellationToken.None);
                }

                if (server != null)
                {
                    await server.CloseAsync(CancellationToken.None);
                }
            }
            finally
            {
                await group.ShutdownGracefullyAsync();
            }
        }
    }

    private static List<Completion> ExpectedCompletions()
    {
        var expected = new List<Completion> { new(Native.IORING_OP_POLL_ADD, Native.POLLIN) };
        for (int i = 0; i < DATA_LENGTH; i++)
        {
            expected.Add(new Completion(Native.IORING_OP_RECV, 1));
        }

        if (!IoUring.IsCqeFSockNonEmptySupported() || !IoUring.IsUnixDomainSocketInqSupported())
        {
            expected.Add(new Completion(Native.IORING_OP_RECV, Native.ERRNO_EAGAIN_NEGATIVE));
        }

        return expected;
    }

    private readonly record struct Completion(byte Opcode, int Res);

    private sealed class ReadHandler(CompletionRecorder recorder) : SimpleChannelInboundHandler<ByteBuf>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            // Discard.
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            recorder.ReadComplete();
        }
    }

    private sealed class CompletionRecorder(int expectedCompletions) : IIoHandlerFactory
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly List<Completion> Completions = new();
        internal int ReadCompleteCount;

        public IIoHandler NewHandler(IThreadAwareExecutor executor)
        {
            return new RecordingIoUringIoHandler(this, IoUringIoHandler.NewFactory().NewHandler(executor));
        }

        internal void Record(IoUringIoEvent evt)
        {
            byte opcode = evt.Opcode();
            if (opcode is Native.IORING_OP_POLL_ADD or Native.IORING_OP_RECV)
            {
                Completions.Add(new Completion(opcode, evt.Res()));
            }
        }

        internal void Handled()
        {
            if (Completions.Count >= expectedCompletions && ReadCompleteCount > 0)
            {
                _done.TrySetResult();
            }
        }

        internal void ReadComplete()
        {
            ReadCompleteCount++;
        }

        internal Task Await(CancellationToken token)
        {
            return _done.Task.WaitAsync(token);
        }
    }

    private sealed class RecordingIoUringIoHandler(CompletionRecorder recorder, IIoHandler inner) : IIoHandler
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
            return inner.Register(new RecordingHandle(recorder, handle));
        }
    }

    private sealed class RecordingHandle(CompletionRecorder recorder, IIoHandle inner) : IIoUringIoHandle
    {
        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            recorder.Record((IoUringIoEvent)ioEvent);
            inner.Handle(registration, ioEvent);
            recorder.Handled();
        }

        public void Registered()
        {
            inner.Registered();
        }

        public void Unregistered()
        {
            inner.Unregistered();
        }

        public void Close()
        {
            inner.Close();
        }
    }
}
