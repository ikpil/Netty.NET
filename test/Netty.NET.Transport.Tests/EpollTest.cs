/*
 * Copyright 2019 The Netty Project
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
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels.Epoll;

namespace Netty.NET.Transport.Tests;

public class EpollTest
{
    [Fact]
    public void TestIsAvailable()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "epoll requires Linux.");
        Assert.True(Epoll.IsAvailable(), Epoll.UnavailabilityCause()?.ToString());
    }

    [Fact(Timeout = 5000)]
    public async Task TestEpollWaitTimeoutAccuracy()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "epoll requires Linux.");
        const int timeoutMs = 200;
        using var epoll = Native.NewEpollCreate();
        var eventArray = new EpollEventArray(8);

        await Task.Run(() =>
        {
            var watch = Stopwatch.StartNew();
            // No fds registered, so this will just wait for the timeout.
            int ready = Native.EpollWait(epoll, eventArray, timeoutMs);
            long elapsedMs = watch.ElapsedMilliseconds;

            Assert.Equal(0, ready);
            Assert.True(elapsedMs >= timeoutMs - 20, $"epoll_wait returned after {elapsedMs} ms.");
            Assert.True(elapsedMs < timeoutMs + 200, $"epoll_wait returned after {elapsedMs} ms.");
        }, TestContext.Current.CancellationToken);
    }

    // Testcase for https://github.com/netty/netty/issues/8444
    [Fact(Timeout = 5000)]
    public async Task TestEpollWaitWithTimeOutMinusOne()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "epoll requires Linux.");
        var eventArray = new EpollEventArray(8);
        using var epoll = Native.NewEpollCreate();
        using var timerFd = Native.NewTimerFd();
        using var eventFd = Native.NewEventFd();
        Native.EpollCtlAdd(epoll, timerFd, Native.EPOLLIN);
        Native.EpollCtlAdd(epoll, eventFd, Native.EPOLLIN);

        var completed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Assert.Equal(1, Native.EpollWait(epoll, eventArray, false));
                // This should have been woken up because of eventfd_write.
                Assert.Equal(eventFd.DangerousGetHandle().ToInt32(), eventArray.Fd(0));
                completed.SetResult(null);
            }
            catch (Exception cause)
            {
                completed.SetResult(cause);
            }
        }) { IsBackground = true };

        thread.Start();
        thread.Join(1000);
        Assert.True(thread.IsAlive);
        Native.EventFdWrite(eventFd, 1);

        Exception error = await completed.Task.WaitAsync(TestContext.Current.CancellationToken);
        thread.Join();
        Assert.Null(error);
    }
}
