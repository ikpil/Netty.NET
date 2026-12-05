/*
 * Copyright 2025 The Netty Project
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
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Tests;

public class NioIoHandlerSourceTest
{
    [Fact(Timeout = 5000)]
    public void TestNioHandlerCanBeDrivenByMainThread()
    {
        IIoHandlerFactory factory = NioIoHandler.NewFactory();
        Thread current = Thread.CurrentThread;
        ConcurrentQueue<Action> tasks = new ConcurrentQueue<Action>();
        // Create our own IoExecutor that is driven by the main thread
        IThreadAwareExecutor executor = new MainThreadExecutor(current, tasks);
        IIoHandlerContext context = new BusySpinContext();
        IIoHandler handler = factory.NewHandler(executor);

        // Open a ServerSocketChannel that we can connect to.
        Socket channel = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        channel.Blocking = false;
        channel.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        channel.Listen(128);
        // Do the connect in another thread so we don't block our io execution loop.
        Thread t = new Thread(() =>
        {
            using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Connect(channel.LocalEndPoint);
        });
        AtomicBoolean acceptedConnection = new AtomicBoolean();
        IIoRegistration registration = handler.Register(new AcceptingHandle(channel, acceptedConnection));
        registration.Submit(NioIoOps.ACCEPT);
        t.Start();

        // Let's loop until our registration was cancelled.
        while (registration.IsValid())
        {
            handler.Run(context);

            for (;;)
            {
                // Execute all tasks that were dispatched.
                if (!tasks.TryDequeue(out Action r))
                {
                    break;
                }

                r();
            }

            if (acceptedConnection.Get())
            {
                // We accepted the connection, let's cancel the registration.
                Assert.True(registration.Cancel());
            }
        }

        // Wait until the connect thread is done.
        t.Join();
        // Let's now close the ServerSocketChannel and after that destroy the IoHandler.
        channel.Close();
        handler.PrepareToDestroy();
        handler.Destroy();
    }

    [Fact]
    public void TestMillisBeforeDeadlineRoundsUp()
    {
        long now = 1_000_000_000L;
        // The timeout is only 0 if the deadline is within 5 microseconds, or already reached.
        Assert.Equal(0L, NioIoHandler.MillisBeforeDeadline(now - 1, now));
        Assert.Equal(0L, NioIoHandler.MillisBeforeDeadline(now, now));
        Assert.Equal(0L, NioIoHandler.MillisBeforeDeadline(now + 1, now));
        Assert.Equal(0L, NioIoHandler.MillisBeforeDeadline(now + 4_999, now));
        // Everything from 5 microseconds up to 1 ms is rounded up to 1 ms, also less than 0.5 ms.
        // After that the timeout grows by 1 ms every ms, 5 microseconds early.
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 5_000, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 100_000, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 499_999, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 500_000, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 999_999, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 1_000_000, now));
        Assert.Equal(1L, NioIoHandler.MillisBeforeDeadline(now + 1_004_999, now));
        Assert.Equal(2L, NioIoHandler.MillisBeforeDeadline(now + 1_005_000, now));
        Assert.Equal(2L, NioIoHandler.MillisBeforeDeadline(now + 2_004_999, now));
        Assert.Equal(3L, NioIoHandler.MillisBeforeDeadline(now + 2_005_000, now));
        Assert.Equal(1_000L, NioIoHandler.MillisBeforeDeadline(now + 1_000_000_000L, now));
    }

    [Fact]
    public void TestMillisBeforeDeadlineDoesNotOverflow()
    {
        long maxMillis = long.MaxValue / 1_000_000L;
        // Far deadlines are capped so they never look like a deadline that is already reached.
        Assert.Equal(maxMillis, NioIoHandler.MillisBeforeDeadline(long.MaxValue - 1, 0));
        Assert.Equal(maxMillis, NioIoHandler.MillisBeforeDeadline(long.MaxValue - 995_000L, 0));
        Assert.Equal(maxMillis, NioIoHandler.MillisBeforeDeadline(long.MaxValue - 995_001L, 0));
        Assert.Equal(maxMillis, NioIoHandler.MillisBeforeDeadline(long.MaxValue - 1_000_000L, 0));
        Assert.True(NioIoHandler.MillisBeforeDeadline(long.MaxValue - 10_000_000L, 0) > 0);
    }

    [Fact]
    public void TestNoBusySpinIfDeadlineIsLessThanHalfAMillisecondAway()
    {
        IThreadAwareExecutor executor = new NoTaskExecutor();
        DeadlineContext context = new DeadlineContext();
        IIoHandler handler = NioIoHandler.NewFactory().NewHandler(executor);
        try
        {
            context.Deadline = SystemTimer.NanoTime() + 300_000L;
            // An event loop calls Run again while the task is not due. If selection returns without waiting,
            // the loop can make many more calls before reaching the deadline.
            int iterations = 0;
            while (SystemTimer.NanoTime() < context.Deadline)
            {
                handler.Run(context);
                iterations++;
            }

            Assert.True(iterations <= 3, $"Run returned {iterations} times before the deadline");
        }
        finally
        {
            handler.PrepareToDestroy();
            handler.Destroy();
        }
    }

    [Fact(Timeout = 10000)]
    public async Task TestWakeupDoesNotCarryOverToNextSelect()
    {
        const long selectTimeoutMillis = 5000;
        var wakeupTimeout = TimeSpan.FromSeconds(2);
        var cancellationToken = TestContext.Current.CancellationToken;
        var selector = new NioIoHandler.SocketSelector();
        Task<int> selection = null;

        try
        {
            selector.Wakeup();
            selection = Task.Run(() => selector.Select(selectTimeoutMillis), cancellationToken);
            Assert.Equal(0, await selection.WaitAsync(wakeupTimeout, cancellationToken));
            Assert.Empty(selector.SelectedKeys);

            var selecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            selection = Task.Run(() =>
            {
                selecting.SetResult();
                return selector.Select(selectTimeoutMillis);
            }, cancellationToken);
            await selecting.Task.WaitAsync(cancellationToken);
            Task quietPeriod = Task.Delay(1000, cancellationToken);
            Assert.Same(quietPeriod, await Task.WhenAny(selection, quietPeriod));

            selector.Wakeup();
            Assert.Equal(0, await selection.WaitAsync(wakeupTimeout, cancellationToken));
            Assert.Empty(selector.SelectedKeys);
        }
        finally
        {
            try
            {
                selector.Wakeup();
                if (selection != null)
                {
                    await selection;
                }
            }
            finally
            {
                selector.Close();
            }
        }
    }

    [Fact(Timeout = 5000)]
    public async Task TestSelectTimeoutAccuracy()
    {
        const int timeoutMillis = 200;
        var selector = new NioIoHandler.SocketSelector();
        Task selection = Task.Run(() =>
        {
            try
            {
                var watch = Stopwatch.StartNew();
                int ready = selector.Select(timeoutMillis);
                long elapsedMillis = watch.ElapsedMilliseconds;

                Assert.Equal(0, ready);
                Assert.True(elapsedMillis >= timeoutMillis - 20, $"Select returned after {elapsedMillis} ms.");
                Assert.True(elapsedMillis < timeoutMillis + 200, $"Select returned after {elapsedMillis} ms.");
            }
            finally
            {
                selector.Close();
            }
        }, CancellationToken.None);

        try
        {
            await selection.WaitAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            if (!selection.IsCompleted)
            {
                selector.Wakeup();
            }
        }
    }

    [Fact(Timeout = 5000)]
    public async Task TestSelectWithoutTimeout()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var idle = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        idle.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        var handler = (NioIoHandler)NioIoHandler.NewFactory().NewHandler(new NoTaskExecutor());
        var selector = handler.UnwrappedSelector();
        Task<int> selection = null;

        try
        {
            handler.Register(new ReadinessHandle(idle)).Submit(NioIoOps.READ);
            IIoRegistration expected = handler.Register(new ReadinessHandle(receiver));
            expected.Submit(NioIoOps.READ);

            var selecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            selection = Task.Run(() =>
            {
                selecting.SetResult();
                return selector.Select(0);
            }, cancellationToken);

            await selecting.Task.WaitAsync(cancellationToken);
            Task quietPeriod = Task.Delay(1000, cancellationToken);
            Assert.Same(quietPeriod, await Task.WhenAny(selection, quietPeriod));
            await quietPeriod;

            Assert.Equal(1, sender.SendTo(new byte[] { 1 }, receiver.LocalEndPoint));
            Assert.Equal(1, await selection.WaitAsync(cancellationToken));
            Assert.Same(expected, Assert.Single(selector.SelectedKeys));
        }
        finally
        {
            try
            {
                if (selection is { IsCompleted: false })
                {
                    selector.Wakeup();
                    await selection.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
                }
            }
            finally
            {
                handler.Destroy();
            }
        }
    }

    private sealed class ReadinessHandle(Socket socket) : NioSelectableChannelIoHandle<Socket>(socket)
    {
        protected override void Handle(Socket channel, NioIoOps key)
        {
            throw new InvalidOperationException("Selection must not dispatch I/O events.");
        }
    }

    private sealed class NoTaskExecutor : IThreadAwareExecutor
    {
        public bool IsExecutorThread(Thread thread)
        {
            return true;
        }

        public void Execute(Action command)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class DeadlineContext : IIoHandlerContext
    {
        internal long Deadline { get; set; }

        public bool CanBlock()
        {
            return true;
        }

        public long DelayNanos(long currentTimeNanos)
        {
            return Math.Max(0, Deadline - currentTimeNanos);
        }

        public long DeadlineNanos()
        {
            return Deadline;
        }
    }

    private sealed class MainThreadExecutor(Thread current, ConcurrentQueue<Action> tasks) : IThreadAwareExecutor
    {
        public bool IsExecutorThread(Thread thread)
        {
            return current == thread;
        }

        public void Execute(Action command)
        {
            tasks.Enqueue(command);
        }
    }

    private sealed class BusySpinContext : IIoHandlerContext
    {
        public bool CanBlock()
        {
            // Just busy spin.
            return false;
        }

        public long DelayNanos(long currentTimeNanos)
        {
            return 0;
        }

        public long DeadlineNanos()
        {
            return -1;
        }
    }

    private sealed class AcceptingHandle(Socket channel, AtomicBoolean acceptedConnection)
        : NioSelectableChannelIoHandle<Socket>(channel)
    {
        protected override void Handle(Socket channel, NioIoOps key)
        {
            if (key.Contains(NioIoOps.ACCEPT))
            {
                try
                {
                    // Just accept the connection and close it.
                    Socket accepted = channel.Accept();
                    accepted.Close();
                }
                catch (Exception)
                {
                    // ignore
                }
                finally
                {
                    acceptedConnection.Set(true);
                }
            }
        }
    }
}
