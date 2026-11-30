/*
 * Copyright 2012 The Netty Project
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
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Collections;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels;

/**
 * Abstract base class for {@link EventLoop}s that execute all its submitted tasks in a single thread.
 */
public abstract class SingleThreadEventLoop : SingleThreadEventExecutor, IEventLoop
{
    protected static readonly int DEFAULT_MAX_PENDING_TASKS = Math.Max(16, SystemPropertyUtil.GetInt("io.netty.eventLoop.maxPendingTasks", int.MaxValue));
    private readonly IQueue<Action> _tailTasks;
    private readonly ConcurrentQueue<Action> _closeCompletions = new();
    private int _pendingCloseCompletions;
    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp)
        : this(parent, executor, addTaskWakesUp, DEFAULT_MAX_PENDING_TASKS, RejectedExecutionHandlers.Reject())
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, IThreadFactory factory, bool addTaskWakesUp)
        : this(parent, new ThreadPerTaskExecutor(factory).Execute, addTaskWakesUp)
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, IThreadFactory threadFactory, bool addTaskWakesUp,
        bool supportSuspension)
        : this(parent, new ThreadPerTaskExecutor(threadFactory).Execute, addTaskWakesUp, supportSuspension)
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp,
        bool supportSuspension)
        : this(parent, executor, addTaskWakesUp, supportSuspension, DEFAULT_MAX_PENDING_TASKS, RejectedExecutionHandlers.Reject())
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, IThreadFactory threadFactory, bool addTaskWakesUp,
        bool supportSuspension, int maxPendingTasks, Action<Action, SingleThreadEventExecutor> rejectedExecutionHandler)
        : this(parent, new ThreadPerTaskExecutor(threadFactory).Execute, addTaskWakesUp, supportSuspension, maxPendingTasks,
            rejectedExecutionHandler)
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp,
        int maxPendingTasks, Action<Action, SingleThreadEventExecutor> rejectedHandler)
        : this(parent, executor, addTaskWakesUp, false, maxPendingTasks, rejectedHandler)
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp,
        bool supportSuspension, int maxPendingTasks, Action<Action, SingleThreadEventExecutor> rejectedHandler)
        : base(parent, executor, addTaskWakesUp, supportSuspension, maxPendingTasks, rejectedHandler)
    {
        _tailTasks = NewTaskQueue(maxPendingTasks);
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp,
        IQueue<Action> taskQueue, IQueue<Action> tailTaskQueue, Action<Action, SingleThreadEventExecutor> rejectedExecutionHandler)
        : this(parent, executor, addTaskWakesUp, false, taskQueue, tailTaskQueue, rejectedExecutionHandler)
    {
    }

    protected SingleThreadEventLoop(IEventExecutorGroup parent, Action<Action> executor, bool addTaskWakesUp,
        bool supportSuspension, IQueue<Action> taskQueue, IQueue<Action> tailTaskQueue,
        Action<Action, SingleThreadEventExecutor> rejectedExecutionHandler)
        : base(parent, executor, addTaskWakesUp, supportSuspension, taskQueue, rejectedExecutionHandler)
    {
        _tailTasks = ObjectUtil.CheckNotNull(tailTaskQueue, "tailTaskQueue");
    }

    public Task RegisterAsync(IChannel channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);

        return channel.RegisterAsync(this, cancellationToken);
    }

    /**
     * Adds a task to be run once at the end of next (or current) {@code eventloop} iteration.
     *
     * @param task to be added.
     */
    public void ExecuteAfterEventLoopIteration(Action task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (IsShutdown())
        {
            Reject();
        }

        if (!_tailTasks.TryEnqueue(task))
        {
            Reject(task);
        }

        if (WakesUpForTask(task))
        {
            bool inEventLoop = InEventLoop();
            if (!inEventLoop && IsSuspensionSupported())
            {
                StartThread();
            }

            Wakeup(inEventLoop);
        }
    }

    /**
     * Removes a task that was added previously via {@link #executeAfterEventLoopIteration(Runnable)}.
     *
     * @param task to be removed.
     *
     * @return {@code true} if the task was removed as a result of this call.
     */
    public bool RemoveAfterEventLoopIterationTask(Action task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return _tailTasks.TryRemove(task);
    }

    // CLR-only native-close admission. A reserved callback survives public task rejection during shutdown.
    internal Action<Action> ReserveCloseCompletion()
    {
        if (!InEventLoop())
        {
            throw new InvalidOperationException("Native close must be reserved by the event-loop owner.");
        }

        _pendingCloseCompletions++;
        return completion =>
        {
            _closeCompletions.Enqueue(() =>
            {
                try
                {
                    completion();
                }
                finally
                {
                    _pendingCloseCompletions--;
                }
            });
            Wakeup(false);
        };
    }

    protected override void AfterRunningAllTasks()
    {
        RunAllTasksFrom(_tailTasks);
        RunCloseCompletions();
    }

    protected override Action TakeTask()
    {
        Action task = base.TakeTask();
        // A native worker wakes a blocking loop with its sentinel. Return executable owner work even in custom loops.
        return task ?? (_closeCompletions.IsEmpty ? null : RunCloseCompletions);
    }

    private void RunCloseCompletions()
    {
        while (_closeCompletions.TryDequeue(out var completion))
        {
            SafeExecute(completion);
        }
    }

    protected override bool ConfirmShutdown()
    {
        bool shutdown = base.ConfirmShutdown();
        return shutdown && _pendingCloseCompletions == 0;
    }

    protected override bool CanSuspend(int state)
    {
        return _pendingCloseCompletions == 0 && base.CanSuspend(state);
    }
    protected bool HasTailTasks => _tailTasks.Size() != 0;
    protected override bool HasTasks()
    {
        return base.HasTasks() || HasTailTasks || !_closeCompletions.IsEmpty;
    }

    public override int PendingTasks()
    {
        return base.PendingTasks() + _tailTasks.Size() + _closeCompletions.Count;
    }

    protected override int GetNumOfRegisteredChannels()
    {
        return RegisteredChannels();
    }

    /**
     * Returns the number of {@link Channel}s registered with this {@link EventLoop} or {@code -1}
     * if operation is not supported. The returned value is not guaranteed to be exact accurate and
     * should be viewed as a best effort.
     */
    public virtual int RegisteredChannels()
    {
        return -1;
    }

    /**
     * @return read-only iterator of active {@link Channel}s registered with this {@link EventLoop}.
     *         The returned value is not guaranteed to be exact accurate and
     *         should be viewed as a best effort. This method is expected to be called from within
     *         event loop.
     * @throws UnsupportedOperationException if operation is not supported by implementation.
     */
    public virtual IEnumerable<IChannel> RegisteredChannelsIterator()
    {
        throw new NotSupportedException();
    }
}
