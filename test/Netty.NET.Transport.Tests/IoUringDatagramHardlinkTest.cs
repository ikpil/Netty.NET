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
using System.Collections.Concurrent;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringDatagramHardlinkTest
{
    private const int DATAGRAM_SIZE = 512;
    private const int BATCH_SIZE = 4;

    [Fact(Timeout = 60000)]
    public Task TestRecvmmsgHardlinkOrder()
    {
        return RunTest(false, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 60000)]
    public Task TestClosePendingRecvmmsgHardlink()
    {
        return RunTest(true, TestContext.Current.CancellationToken);
    }

    private static async Task RunTest(bool closePending, CancellationToken token)
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        var recorder = new CompletionRecorder();
        var group = new MultiThreadIoEventLoopGroup(1, recorder);
        IChannel receiver = null;
        IChannel sender = null;
        try
        {
            receiver = await NewBootstrap(group).Handler(new ChannelInboundHandlerAdapter())
                    .BindAsync(NetUtil.LOCALHOST4, 0, token);
            sender = await new Bootstrap().Group(group)
                    .ChannelFactory(() => new IoUringDatagramChannel(SocketProtocolFamily.Inet))
                    .Handler(new ChannelInboundHandlerAdapter()).BindAsync(NetUtil.LOCALHOST4, 0, token);

            // All linked receives must wait for the first datagram, including the MSG_DONTWAIT requests.
            await Task.Delay(100, token);
            Assert.Empty(recorder.Completions);

            await sender.WriteAndFlushAsync(new DatagramPacket(
                    sender.Alloc().Buffer(DATAGRAM_SIZE).WriteZero(DATAGRAM_SIZE),
                    (IPEndPoint)receiver.LocalAddress()), token);
            await recorder.Await(BATCH_SIZE, token);

            if (closePending)
            {
                await receiver.CloseAsync(token);
                await recorder.Await(BATCH_SIZE * 2, token);
                Assert.DoesNotContain(Native.ERRNO_EBADF_NEGATIVE, recorder.Completions);
            }
            else
            {
                Assert.Equal(new[]
                {
                    DATAGRAM_SIZE,
                    Native.ERRNO_EAGAIN_NEGATIVE,
                    Native.ERRNO_EAGAIN_NEGATIVE,
                    Native.ERRNO_EAGAIN_NEGATIVE
                }, recorder.Completions.ToArray());
            }
        }
        finally
        {
            if (sender != null)
            {
                await sender.CloseAsync();
            }

            if (receiver != null)
            {
                await receiver.CloseAsync();
            }

            await group.ShutdownGracefullyAsync();
        }
    }

    private static Bootstrap NewBootstrap(MultiThreadIoEventLoopGroup group)
    {
        return new Bootstrap().Group(group)
                .ChannelFactory(() => new IoUringDatagramChannel(SocketProtocolFamily.Inet))
                .Option(ChannelOption.RECVBUF_ALLOCATOR, new FixedRecvByteBufAllocator(BATCH_SIZE * DATAGRAM_SIZE))
                .Option(IoUringChannelOption.MAX_DATAGRAM_PAYLOAD_SIZE, DATAGRAM_SIZE);
    }

    private sealed class CompletionRecorder : IIoHandlerFactory
    {
        internal readonly ConcurrentQueue<int> Completions = new();
        private readonly SemaphoreSlim _available = new(0);

        internal void Record(IoUringIoEvent evt)
        {
            if (evt.Opcode() == Native.IORING_OP_RECVMSG)
            {
                Completions.Enqueue(evt.Res());
                _available.Release();
            }
        }

        internal async Task Await(int count, CancellationToken token)
        {
            while (Completions.Count < count)
            {
                await _available.WaitAsync(token);
            }
        }

        public IIoHandler NewHandler(IThreadAwareExecutor executor)
        {
            return new RecordingIoUringIoHandler(this, IoUringIoHandler.NewFactory().NewHandler(executor));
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
