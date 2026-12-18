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
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringCustomIoHandleTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact(Timeout = 60_000)]
    public async Task TestLongUserDataCompletionPreservesSubmittedUserData()
    {
        LoadJNI();
        IIoEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            var handle = new TestHandle();
            IIoRegistration registration = await Register(group, handle).WaitAsync(TestContext.Current.CancellationToken);

            long firstSubmittedId = registration.Submit(Nop(70_000L));
            Assert.NotEqual(0L, firstSubmittedId);
            Assert.Equal(70_000L, handle.AwaitUserData());

            long secondSubmittedId = registration.Submit(Nop(80_000L));
            Assert.NotEqual(firstSubmittedId, secondSubmittedId);
            Assert.Equal(80_000L, handle.AwaitUserData());

            Assert.True(registration.Cancel());
        }
        finally
        {
            await Shutdown(group);
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task TestShortUserDataUsesFastPath()
    {
        LoadJNI();
        IIoEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            var handle = new TestHandle();
            IIoRegistration registration = await Register(group, handle).WaitAsync(TestContext.Current.CancellationToken);

            long firstSubmittedId = registration.Submit(Nop(123L));
            long secondSubmittedId = registration.Submit(Nop(123L));

            Assert.NotEqual(0L, firstSubmittedId);
            Assert.NotEqual(0L, secondSubmittedId);
            Assert.Equal(123L, handle.AwaitUserData());
            Assert.Equal(123L, handle.AwaitUserData());

            Assert.True(registration.Cancel());
        }
        finally
        {
            await Shutdown(group);
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task TestOffExecutorSubmitWithLongUserData()
    {
        LoadJNI();
        IIoEventLoopGroup group = new MultiThreadIoEventLoopGroup(1, IoUringIoHandler.NewFactory());
        try
        {
            var handle = new TestHandle();
            IIoRegistration registration = await Register(group, handle).WaitAsync(TestContext.Current.CancellationToken);

            long submittedId = 0;
            Exception submitFailure = null;
            var submitter = new Thread(() =>
            {
                try
                {
                    submittedId = registration.Submit(Nop(90_000L));
                }
                catch (Exception cause)
                {
                    submitFailure = cause;
                }
            });

            submitter.Start();
            submitter.Join();

            if (submitFailure != null)
            {
                ExceptionDispatchInfo.Throw(submitFailure);
            }

            Assert.NotEqual(0L, submittedId);
            Assert.Equal(90_000L, handle.AwaitUserData());

            Assert.True(registration.Cancel());
        }
        finally
        {
            await Shutdown(group);
        }
    }

    private static Task<IIoRegistration> Register(IIoEventLoopGroup group, IIoUringIoHandle handle)
    {
        IIoEventLoop loop = group.Next();
        return loop.RegisterAsync(handle);
    }

    private static Task Shutdown(IIoEventLoopGroup group)
    {
        return group.ShutdownGracefullyAsync();
    }

    private static IoUringIoOps Nop(long userData)
    {
        return new IoUringIoOps(Native.IORING_OP_NOP, 0, 0, -1, 0, 0, 0, 0, userData, 0, 0, 0, 0);
    }

    private sealed class TestHandle : IIoUringIoHandle
    {
        private readonly BlockingCollection<long> _completions = new();

        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            var evt = (IoUringIoEvent)ioEvent;
            Assert.Equal(Native.IORING_OP_NOP, evt.Opcode());
            Assert.True(evt.Res() >= 0);
            _completions.Add(evt.UserData());
        }

        internal long AwaitUserData()
        {
            Assert.True(_completions.TryTake(out long userData, 10_000, TestContext.Current.CancellationToken));
            return userData;
        }

        public void Close()
        {
            // Noop
        }
    }
}
