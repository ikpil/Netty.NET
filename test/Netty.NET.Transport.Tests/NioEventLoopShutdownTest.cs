/*
 * Copyright 2026 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed
 * under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
 * CONDITIONS OF ANY KIND, either express or implied. See the License for the
 * specific language governing permissions and limitations under the License.
 */

using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class NioEventLoopShutdownTest
{
    // https://github.com/netty/netty/issues/17897 (shutdown starts while the event loop runs a task)
    [Fact(Timeout = 30000)]
    public async Task ShutdownWithZeroQuietPeriodClosesChannelsWhileTaskIsRunning()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IEventLoopGroup boss = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IEventLoopGroup worker = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var taskStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseTask = new ManualResetEventSlim();
        IChannel server = null;

        try
        {
            server = await Bind(boss, worker, accepted, null, cancellationToken);
            using Socket client = await Connect(server, cancellationToken);
            IChannel child = await accepted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            child.EventLoop().Execute(() =>
            {
                taskStarted.SetResult();
                AwaitQuietly(releaseTask);
            });
            await taskStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            // Start the shutdown while the task is still running, then let the task finish.
            Task shutdown = worker.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(15));
            releaseTask.Set();
            await shutdown.WaitAsync(cancellationToken);

            Assert.True(worker.IsTerminated());
            await AssertPeerSeesClose(client, cancellationToken);
            Assert.False(child.IsOpen(), "child channel must be closed when its event loop terminates");
        }
        finally
        {
            releaseTask.Set();
            await CloseAll(server, boss, worker);
        }
    }

    // https://github.com/netty/netty/issues/17897 (a registration runs after shutdown started)
    [Fact(Timeout = 30000)]
    public async Task ShutdownWithZeroQuietPeriodClosesChannelRegisteredDuringShutdown()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IEventLoopGroup boss = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IEventLoopGroup worker = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var accepted = new TaskCompletionSource<IChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registrationQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseBlocker = new ManualResetEventSlim();
        IChannel server = null;

        try
        {
            server = await Bind(boss, worker, accepted, new AcceptObserver(registrationQueued), cancellationToken);
            // Keep the worker busy so the child registration waits in its task queue.
            IEventLoop workerLoop = worker.Next();
            workerLoop.Execute(() =>
            {
                blockerStarted.SetResult();
                AwaitQuietly(releaseBlocker);
            });
            await blockerStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            using Socket client = await Connect(server, cancellationToken);
            await registrationQueued.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            Task shutdown = worker.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(15));
            releaseBlocker.Set();
            await shutdown.WaitAsync(cancellationToken);

            Assert.True(worker.IsTerminated());
            await AssertPeerSeesClose(client, cancellationToken);
        }
        finally
        {
            releaseBlocker.Set();
            await CloseAll(server, boss, worker);
        }
    }

    // A registration queued while the event loop is suspending must be rejected during shutdown.
    [Fact(Timeout = 30000)]
    public async Task RegistrationQueuedWhileSuspendingIsClosedOnShutdown()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var ioLoopExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        SingleThreadIoEventLoop loop = new SuspendingIoEventLoop(ioLoopExited, resume);
        NioSocketChannel channel = new NioSocketChannel();

        try
        {
            await loop.SubmitAsync(() => { }).WaitAsync(cancellationToken);
            Assert.True(loop.TrySuspend());
            await ioLoopExited.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            // The executor is still suspending, so this queues the registration without starting a thread.
            Task registration = loop.RegisterAsync(channel, cancellationToken);
            Task shutdown = loop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(15));
            resume.Set();
            await shutdown.WaitAsync(cancellationToken);

            await channel.CloseFuture().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            _ = registration.Exception;
        }
        finally
        {
            resume.Set();
            channel.CloseForcibly();
            await loop.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.Zero);
        }
    }

    [Fact(Timeout = 30_000)]
    public async Task TestCloseEventLoopGroupWhileConnected()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var acceptedChannels = new ConcurrentQueue<IChannel>();

        try
        {
            IChannel server = await new ServerBootstrap()
                .Group(group)
                .Channel<NioServerSocketChannel>()
                .ChildHandler(new AcceptedChannelHandler(acceptedChannels))
                .BindAsync(0, cancellationToken);
            IChannel client = await new Bootstrap()
                .Group(group)
                .Channel<NioSocketChannel>()
                .Handler(new ChannelInboundHandlerAdapter())
                .ConnectAsync(server.LocalAddress(), cancellationToken);

            await group.ShutdownGracefullyAsync().WaitAsync(cancellationToken);
            await client.CloseFuture().WaitAsync(cancellationToken);
            await server.CloseFuture().WaitAsync(cancellationToken);
            Assert.True(acceptedChannels.TryDequeue(out IChannel child), "The server did not accept the connection.");
            await child.CloseFuture().WaitAsync(cancellationToken);
            Assert.Empty(acceptedChannels);
        }
        catch
        {
            if (!group.IsShutdown())
            {
                await group.ShutdownGracefullyAsync().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }

            throw;
        }
    }

    private sealed class AcceptedChannelHandler(ConcurrentQueue<IChannel> acceptedChannels) : ChannelInboundHandlerAdapter
    {
        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            acceptedChannels.Enqueue(ctx.Channel());
        }
    }

    private static Task<IChannel> Bind(IEventLoopGroup boss, IEventLoopGroup worker,
            TaskCompletionSource<IChannel> accepted, ChannelInboundHandlerAdapter serverHandler,
            CancellationToken cancellationToken)
    {
        ServerBootstrap bootstrap = new ServerBootstrap()
                .Group(boss, worker)
                .Channel<NioServerSocketChannel>()
                .ChildOption(ChannelOption.SO_LINGER, 0)
                .ChildHandler(new ActionChannelInitializer<IChannel>(ch => accepted.SetResult(ch)));
        if (serverHandler != null)
        {
            bootstrap.Handler(serverHandler);
        }

        return bootstrap.BindAsync(IPAddress.Loopback, 0, cancellationToken);
    }

    private static async Task<Socket> Connect(IChannel server, CancellationToken cancellationToken)
    {
        Socket client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await client.ConnectAsync(server.LocalAddress(), cancellationToken).AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // If the accepted socket is never closed, the client read times out.
    private static async Task AssertPeerSeesClose(Socket client, CancellationToken cancellationToken)
    {
        try
        {
            int read = await client.ReceiveAsync(new byte[1].AsMemory(), SocketFlags.None, cancellationToken).AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Assert.Equal(0, read);
        }
        catch (TimeoutException)
        {
            Assert.Fail("the server side socket was left open after the event loop terminated");
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset)
        {
            // Connection reset (SO_LINGER 0) is also a valid way of being closed.
        }
    }

    private static async Task CloseAll(IChannel server, IEventLoopGroup boss, IEventLoopGroup worker)
    {
        if (server != null)
        {
            await server.CloseAsync();
        }

        await boss.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(15));
        await worker.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(15));
    }

    private static void AwaitQuietly(ManualResetEventSlim latch)
    {
        try
        {
            latch.Wait(TimeSpan.FromSeconds(15));
        }
        catch (ThreadInterruptedException)
        {
            Thread.CurrentThread.Interrupt();
        }
    }

    // Completes once the ServerBootstrap acceptor queued the child registration on the worker.
    private sealed class AcceptObserver(TaskCompletionSource registrationQueued) : ChannelInboundHandlerAdapter
    {
        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            ctx.FireChannelRead(msg);
            registrationQueued.TrySetResult();
        }
    }

    private sealed class SuspendingIoEventLoop(TaskCompletionSource ioLoopExited, ManualResetEventSlim resume)
            : SingleThreadIoEventLoop(null, new DefaultThreadFactory("suspend-test"), NioIoHandler.NewFactory())
    {
        protected override void Run()
        {
            base.Run();
            if (!IsShuttingDown())
            {
                // Hold the thread before the executor re-reads its state, so the test can queue a registration.
                ioLoopExited.TrySetResult();
                AwaitQuietly(resume);
            }
        }
    }
}
