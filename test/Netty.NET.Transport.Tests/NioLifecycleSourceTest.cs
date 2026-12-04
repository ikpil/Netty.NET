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
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1051 // Original operation ordering and independent cleanup.
public class NioEventLoopSourceTest
{
    private const int MaxPendingTasks = 1024;

    [Theory]
    [InlineData(4999, 0)]
    [InlineData(5000, 1)]
    [InlineData(499999, 1)]
    [InlineData(1005000, 2)]
    [InlineData(long.MaxValue - 1, long.MaxValue / 1_000_000)]
    public void TestSelectDeadlineRoundsUp(long deadline, long expected)
    {
        Assert.Equal(expected, NioIoHandler.MillisBeforeDeadline(deadline, 0));
    }

    [Fact(Timeout = 5000)]
    public async Task TestScheduleBigDelayNotOverflow()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        using var cancel = new CancellationTokenSource();

        try
        {
            IEventLoop loop = group.Next();
            Task future = loop.ScheduleAsync(() =>
            {
                // NOOP
            }, TimeSpan.MaxValue, cancel.Token);
            Assert.NotSame(future, await Task.WhenAny(future, Task.Delay(1000, cancellationToken)));

            await loop.ScheduleAsync(() =>
            {
            }, TimeSpan.FromMilliseconds(1), cancellationToken).WaitAsync(cancellationToken);
            Assert.False(future.IsCompleted);

            cancel.Cancel();
            Assert.True(future.IsCanceled);
        }
        finally
        {
            await group.StopAsync();
        }
    }

    [Fact(Timeout = 60000)]
    public async Task TestTaskRemovalOnShutdownThrowsNoUnsupportedOperationException()
    {
        Exception error = null;
        Action task = () =>
        { /* NOOP */
        };

        // Just run often enough to trigger it normally.
        for (int i = 0; i < 250; i++)
        {
            var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
            var loop = (SingleThreadEventExecutor) group.Next();
            using var started = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    for (;;)
                    {
                        loop.Execute(task);
                        started.Set();
                        // Shutdown still accepts work until the loop stops completely.
                        while (loop.PendingTasks() > MaxPendingTasks && !loop.IsShutdown())
                        {
                            Thread.Yield();
                        }
                    }
                }
                catch (Exception cause)
                {
                    Interlocked.Exchange(ref error, cause);
                }
            }) { IsBackground = true };

            try
            {
                thread.Start();
                started.Wait(TestContext.Current.CancellationToken);
                await group.StopAsync().WaitAsync(TestContext.Current.CancellationToken);
                Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
                Assert.IsType<RejectedExecutionException>(Volatile.Read(ref error));
                error = null;
            }
            finally
            {
                await group.StopAsync();
                thread.Join(TimeSpan.FromSeconds(5));
            }
        }
    }

    [Fact(Timeout = 3000)]
    public async Task TestChannelsRegistered()
    {
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        var loop = (SingleThreadIoEventLoop)group.Next();
        var ch1 = new NioServerSocketChannel();
        var ch2 = new NioServerSocketChannel();

        try
        {
            Assert.Equal(0, await RegisteredChannels(loop));
            await loop.RegisterAsync(ch1);
            await loop.RegisterAsync(ch2);
            Assert.Equal(2, await RegisteredChannels(loop));
            await ch1.DeregisterAsync();
            int registered;

            // As SelectionKeys are removed in a lazy fashion in the JDK implementation we may need to query a few
            // times before we see the right number of registered chanels.
            // CLR registration is tracked directly; keep the original polling/owner barrier.
            while ((registered = await RegisteredChannels(loop)) == 2)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Equal(1, registered);
        }
        finally
        {
            await ch1.CloseAsync();
            await ch2.CloseAsync();
            await group.StopAsync();
        }
    }

    // Only reliable if run from event loop
    // The deprecated NioEventLoop is not ported, so the count is read from the loop's NioIoHandler.
    private static Task<int> RegisteredChannels(SingleThreadIoEventLoop loop)
    {
        return loop.SubmitAsync(() => ((NioIoHandler)typeof(SingleThreadIoEventLoop)
            .GetMethod("IoHandler", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(loop, null)).NumRegistered()).WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact(Timeout = 3000)]
    public async Task TestSelectableChannel()
    {
        IIoEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());
        IIoEventLoop loop = group.Next();

        try
        {
            IChannel channel = new NioServerSocketChannel();
            await loop.RegisterAsync(channel);
            await channel.BindAsync(new IPEndPoint(IPAddress.Loopback, 0));

            Socket selectableChannel = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            selectableChannel.Blocking = false;

            try
            {
                selectableChannel.Connect(channel.LocalAddress());
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock)
            {
            }

            using CountdownEvent latch = new CountdownEvent(1);

            IIoRegistration registration = await loop.RegisterAsync(
                            new LatchHandle(selectableChannel, latch));

            registration.Submit(NioIoOps.ValueOf(NioIoOps.CONNECT.Value()));

            latch.Wait(TestContext.Current.CancellationToken);

            selectableChannel.Close();
            await channel.CloseAsync();
        }
        finally
        {
            _ = group.ShutdownGracefullyAsync();
        }
    }

    private sealed class LatchHandle(Socket channel, CountdownEvent latch) : NioSelectableChannelIoHandle<Socket>(channel)
    {
        protected override void Handle(Socket channel, NioIoOps key)
        {
            if (!latch.IsSet)
            {
                latch.Signal();
            }
        }
    }
}

public class TcpServerSocketSourceTest
{
    [Fact]
    public async Task TestCloseOnError()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var channel = new ProbeServer(socket);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            await group.RegisterAsync(channel);
            await channel.BindAsync(new IPEndPoint(IPAddress.Loopback, 0));
            Assert.False(channel.ShouldClose(new IOException()));
            Assert.True(channel.ShouldClose(new ArgumentException()));
            await channel.CloseAsync();
        }
        finally
        {
            await channel.CloseAsync();
            await group.StopAsync();
        }
    }

    [Fact]
    public async Task TestIsActiveFalseAfterClose()
    {
        var channel = new NioServerSocketChannel();
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            await group.RegisterAsync(channel);
            await channel.BindAsync(new IPEndPoint(IPAddress.Loopback, 0));
            Assert.True(channel.IsActive());
            Assert.True(channel.IsOpen());
            await channel.CloseAsync();
            Assert.False(channel.IsOpen());
            Assert.False(channel.IsActive());
        }
        finally
        {
            await channel.CloseAsync();
            await group.StopAsync();
        }
    }
    private sealed class ProbeServer(Socket socket) : NioServerSocketChannel(socket)
    {
        internal bool ShouldClose(Exception error)
        {
            return CloseOnReadError(error);
        }
    }
}

public class AbstractSocketChannelOptionsSourceTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestNioChannelOption(bool server)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        IChannel channel = server ? new NioServerSocketChannel(socket) : new NioSocketChannel(socket);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            bool value1 = (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress) != 0;
            Assert.True(channel.Config().TryGetOption(ChannelOption.SO_REUSEADDR, out bool value2));
            Assert.Equal(value1, value2);
            channel.Config().SetOption(ChannelOption.SO_REUSEADDR, !value2);
            bool value3 = (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress) != 0;
            Assert.True(channel.Config().TryGetOption(ChannelOption.SO_REUSEADDR, out bool value4));
            Assert.Equal(value3, value4);
            Assert.NotEqual(value1, value4);
        }
        finally
        {
            await group.RegisterAsync(channel);
            await channel.CloseAsync();
            await group.StopAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestGetOptions(bool server)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        IChannel channel = server ? new NioServerSocketChannel(socket) : new NioSocketChannel(socket);
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            channel.Config().GetOptions();
        }
        finally
        {
            await group.RegisterAsync(channel);
            await channel.CloseAsync();
            await group.StopAsync();
        }
    }
}
