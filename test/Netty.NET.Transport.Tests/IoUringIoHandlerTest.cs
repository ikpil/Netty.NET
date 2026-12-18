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
using System.Threading;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringIoHandlerTest
{
    private static void LoadJNI()
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
    }

    [Fact]
    public void TestOptions()
    {
        LoadJNI();
        var config = new IoUringIoHandlerConfig();
        config.SetMaxBoundedWorker(2)
            .SetMaxUnboundedWorker(2)
            .SetRingSize(4);

        IIoHandlerFactory ioHandlerFactory = IoUringIoHandler.NewFactory(config);
        IIoHandler handler = ioHandlerFactory.NewHandler(new TestExecutor(false));
        handler.Initialize();
        handler.PrepareToDestroy();
        handler.Destroy();
    }

    [Fact]
    public void TestSkipNotSupported()
    {
        LoadJNI();
        IIoHandlerFactory ioHandlerFactory = IoUringIoHandler.NewFactory();
        IIoHandler handler = ioHandlerFactory.NewHandler(new TestExecutor(true));
        handler.Initialize();
        var handle = new TestHandle();
        IIoRegistration registration = handler.Register(handle);

        Assert.Throws<ArgumentException>(() => registration.Submit(
            new IoUringIoOps(Native.IORING_OP_NOP, Native.IOSQE_CQE_SKIP_SUCCESS,
                0, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0)));
        Assert.True(registration.Cancel());
        Assert.False(registration.IsValid());

        handler.PrepareToDestroy();
        handler.Destroy();
        Assert.False(handle.Called);
    }

    [Fact]
    public void TestSetCqSizeOptions()
    {
        LoadJNI();
        Assert.SkipWhen(SetUpCQSizeUnavailable(), "CQ size configuration is unavailable.");

        var config = new IoUringIoHandlerConfig();
        config.SetMaxBoundedWorker(2)
            .SetMaxUnboundedWorker(2)
            .SetRingSize(4)
            .SetCqSize(32);

        IIoHandlerFactory ioHandlerFactory = IoUringIoHandler.NewFactory(config);
        IIoHandler handler = ioHandlerFactory.NewHandler(new TestExecutor(false));
        handler.Initialize();
        handler.PrepareToDestroy();
        handler.Destroy();
    }

    [Fact]
    public void TestSubmitAfterDestroy()
    {
        LoadJNI();
        IIoHandlerFactory ioHandlerFactory = IoUringIoHandler.NewFactory();
        IIoHandler handler = ioHandlerFactory.NewHandler(new TestExecutor(true));
        handler.Initialize();
        var handle = new TestHandle();
        IIoRegistration registration = handler.Register(handle);
        handler.PrepareToDestroy();
        handler.Destroy();

        Assert.Throws<InvalidOperationException>(() => registration.Submit(
            new IoUringIoOps(Native.IORING_OP_NOP, 0, 0, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0)));
        Assert.False(handle.Called);
    }

    private static bool SetUpCQSizeUnavailable()
    {
        return !IoUring.IsSetupCqeSizeSupported();
    }

    private sealed class TestExecutor(bool isExecutorThread) : IThreadAwareExecutor
    {
        public bool IsExecutorThread(Thread thread)
        {
            return isExecutorThread;
        }

        public void Execute(Action command)
        {
            command();
        }
    }

    private sealed class TestHandle : IIoUringIoHandle
    {
        // The event loop can catch an xUnit exception. Check the call again after shutdown.
        internal bool Called { get; private set; }

        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            Called = true;
            Assert.Fail("Unexpected completion");
        }

        public void Close()
        {
            // Noop
        }
    }
}
