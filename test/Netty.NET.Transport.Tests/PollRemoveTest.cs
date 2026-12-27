/*
 * Copyright 2024 The Netty Project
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
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Handler.Logging;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class PollRemoveTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    private static async Task IoUringTest(CancellationToken cancellationToken)
    {
        var bossGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());

        try
        {
            var b = new ServerBootstrap();
            b.Group(bossGroup)
                .Channel<IoUringServerSocketChannel>()
                .Handler(new LoggingHandler(LogLevel.TRACE))
                .ChildHandler(new ActionChannelInitializer<ISocketChannel>(_ =>
                {
                }));

            IChannel sc = await b.BindAsync(0, cancellationToken);
            await sc.CloseAsync(cancellationToken);
        }
        finally
        {
            await bossGroup.ShutdownGracefullyAsync();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task Test()
    {
        LoadJNI();
        await IoUringTest(TestContext.Current.CancellationToken);
        await IoUringTest(TestContext.Current.CancellationToken);
    }

    // Supplemental check that closing after a real accept cancels the next pending read.
    [Theory(Timeout = 10000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseAfterAccept(bool autoRead)
    {
        LoadJNI();
        var token = TestContext.Current.CancellationToken;
        var bossGroup = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        var accepted = Channel.CreateUnbounded<ISocketChannel>();

        try
        {
            IChannel server = await new ServerBootstrap()
                .Group(bossGroup)
                .Channel<IoUringServerSocketChannel>()
                .Option(ChannelOption.AUTO_READ, autoRead)
                .ChildOption(ChannelOption.AUTO_READ, autoRead)
                .ChildHandler(new ActionChannelInitializer<ISocketChannel>(ch =>
                {
                    ch.Pipeline().AddLast(new EchoHandler(accepted.Writer));
                }))
                .BindAsync(IPAddress.Loopback, 0, token);

            using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await client.ConnectAsync(server.LocalAddress(), token);
            if (!autoRead)
            {
                server.Read();
            }

            ISocketChannel child = await accepted.Reader.ReadAsync(token);
            Assert.IsType<IoUringSocketChannel>(child);
            Assert.Same(server, child.Parent());
            Assert.Same(server.EventLoop(), child.EventLoop());

            var data = new byte[1];
            for (byte value = 1; value <= 3; value++)
            {
                if (!autoRead)
                {
                    child.Read();
                }

                data[0] = value;
                Assert.Equal(1, await client.SendAsync(data, SocketFlags.None, token));
                data[0] = 0;
                Assert.Equal(1, await client.ReceiveAsync(data, SocketFlags.None, token));
                Assert.Equal(value, data[0]);
            }

            if (!autoRead)
            {
                server.Config().SetAutoRead(true);
                server.Config().SetAutoRead(false);
                server.Read();

                using var next = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await next.ConnectAsync(server.LocalAddress(), token);
                ISocketChannel second = await accepted.Reader.ReadAsync(token);
                Assert.Same(server, second.Parent());
                await second.CloseAsync(token);
            }

            await server.CloseAsync(token);
            Assert.False(server.IsOpen());
            client.Shutdown(SocketShutdown.Send);
            await child.CloseFuture().WaitAsync(token);
            Assert.False(child.IsOpen());
        }
        finally
        {
            await bossGroup.ShutdownGracefullyAsync();
        }
    }

    // Inject one would-block completion without depending on the kernel's accept timing.
    [Fact(Timeout = 10000)]
    public async Task AcceptWouldBlockCompletesReadWithoutClosing()
    {
        LoadJNI();
        var token = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, new WouldBlockFactory());
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            IChannel server = await new ServerBootstrap()
                .Group(group)
                .Channel<IoUringServerSocketChannel>()
                .Option(ChannelOption.AUTO_READ, false)
                .Handler(new ReadObserver(completed))
                .ChildHandler(new ChannelInboundHandlerAdapter())
                .BindAsync(IPAddress.Loopback, 0, token);

            server.Read();
            await completed.Task.WaitAsync(token);
            Assert.True(server.IsActive());
            await server.CloseAsync(token);
        }
        finally
        {
            await group.ShutdownGracefullyAsync();
        }
    }

    private sealed class ReadObserver(TaskCompletionSource completed) : ChannelInboundHandlerAdapter
    {
        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            ctx.FireChannelReadComplete();
            ctx.Executor().Execute(() => completed.TrySetResult());
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            completed.TrySetException(cause);
        }
    }

    private sealed class WouldBlockFactory : IIoHandlerFactory
    {
        public IIoHandler NewHandler(IThreadAwareExecutor executor)
        {
            return new WouldBlockHandler(executor, IoUringIoHandler.NewFactory().NewHandler(executor));
        }
    }

    private sealed class WouldBlockHandler(IThreadAwareExecutor executor, IIoHandler inner) : IIoHandler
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
            return new WouldBlockRegistration(executor, handle, inner.Register(handle));
        }
    }

    private sealed class WouldBlockRegistration(IThreadAwareExecutor executor, IIoHandle handle,
        IIoRegistration inner) : IIoRegistration
    {
        public long Submit(IIoOps ops)
        {
            var op = (IoUringIoOps)ops;
            if (op.Opcode() != Native.IORING_OP_ACCEPT)
            {
                return inner.Submit(ops);
            }

            executor.Execute(() => handle.Handle(this,
                new IoUringIoEvent(Native.ERRNO_EAGAIN_NEGATIVE, 0, op.Opcode(), op.UserData())));
            return 1;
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

    private sealed class EchoHandler(ChannelWriter<ISocketChannel> accepted) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            accepted.TryWrite((ISocketChannel)ctx.Channel());
            ctx.FireChannelActive();
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            _ = ctx.WriteAndFlushAsync(msg);
        }
    }
}
