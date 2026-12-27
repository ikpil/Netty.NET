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
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringIoHandler : IIoHandler
{
    private static readonly IInternalLogger Logger = InternalLoggerFactory.GetInstance(typeof(IoUringIoHandler));
    private const int WAKEUP_CLOSED = 1 << 30;
    private const long INVALID_ID = 0;
    private static readonly long EVENTFD_TOKEN = PendingOpMap.Token(1);
    private static readonly long RINGFD_TOKEN = PendingOpMap.Token(2);
    private readonly Native.RingBuffer _ringBuffer;
    private readonly Dictionary<short, IoUringBufferRing> _registeredIoUringBufferRing = new();
    private readonly Dictionary<int, DefaultIoUringIoRegistration> _registrations = new();
    private readonly IThreadAwareExecutor _executor;
    private readonly PendingOpMap _pendingOps;
    private readonly IoUringSharedIovArray _iovArray;
    private readonly SafeFileHandle _eventFd;
    private readonly nint _eventFdReadBufAddress;
    private readonly nint _timeoutMemoryAddress;
    private readonly CompletionQueue.CompletionCallback _completionCallback;
    private int _eventFdAsyncNotify;
    private int _wakeupWriters;
    private long _eventFdReadSubmitted;
    private bool _eventFdClosing;
    private bool _submittedZeroCopy;
    private volatile bool _shuttingDown;
    private bool _closeCompleted;
    private int _nextRegistrationId = 1;

    internal IoUringIoHandler(IThreadAwareExecutor executor, IoUringIoHandlerConfig config)
    {
        IoUring.EnsureAvailability();
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        ArgumentNullException.ThrowIfNull(config);
        _completionCallback = Handle;
        uint setupFlags = Native.SetupFlags(config.SingleIssuer());
        int cqSize = 2 * config.GetRingSize();
        if (config.NeedSetupCqeSize())
        {
            setupFlags |= Native.IORING_SETUP_CQSIZE;
            cqSize = config.GetCqSize();
        }

        _ringBuffer = Native.CreateRingBuffer(config.GetRingSize(), cqSize, setupFlags);
        try
        {
            if (IoUring.IsRegisterIowqMaxWorkersSupported() && config.NeedRegisterIowqMaxWorker())
            {
                int result = Native.IoUringRegisterIoWqMaxWorkers(_ringBuffer.Fd,
                    Math.Max(config.GetMaxBoundedWorker(), 0), Math.Max(config.GetMaxUnboundedWorker(), 0));
                if (result < 0)
                {
                    throw new IOException("io_uring_register failed", new Win32Exception(-result));
                }
            }

            var configs = config.GetInternBufferRingConfigs();
            if (configs != null)
            {
                foreach (var bufferConfig in configs)
                {
                    _registeredIoUringBufferRing.Add(bufferConfig.BufferGroupId(), NewBufferRing(_ringBuffer.Fd, bufferConfig));
                }
            }

            _pendingOps = new PendingOpMap(IoUring.DEFAULT_PENDING_OPS_INITIAL_CAPACITY);
            _iovArray = new IoUringSharedIovArray(IoUring.NUM_ELEMENTS_IOVEC);
            _eventFd = Native.NewBlockingEventFd();
            _eventFdReadBufAddress = Marshal.AllocHGlobal(sizeof(long));
            _timeoutMemoryAddress = Marshal.AllocHGlobal(2 * sizeof(long));
        }
        catch
        {
            foreach (var ring in _registeredIoUringBufferRing.Values)
            {
                ring.Close();
            }

            _ringBuffer.Close();
            _iovArray?.Release();
            _eventFd?.Dispose();
            Marshal.FreeHGlobal(_eventFdReadBufAddress);
            throw;
        }
    }

    public void Initialize()
    {
        _ringBuffer.Enable();
        foreach (var ring in _registeredIoUringBufferRing.Values)
        {
            ring.Initialize();
        }
    }

    public int Run(IIoHandlerContext context)
    {
        if (_closeCompleted)
        {
            if (context.ShouldReportActiveIoTime())
            {
                context.ReportActiveIoTime(0);
            }

            return 0;
        }

        var sq = _ringBuffer.IoUringSubmissionQueue();
        var cq = _ringBuffer.IoUringCompletionQueue();
        if (!cq.HasCompletions() && context.CanBlock())
        {
            if (_eventFdReadSubmitted == 0)
            {
                SubmitEventFdRead();
            }

            long timeoutNanos = context.DeadlineNanos() == -1 ? -1 : context.DelayNanos(SystemTimer.NanoTime());
            SubmitAndWaitWithTimeout(sq, false, timeoutNanos);
        }
        else
        {
            SubmitAndClearNow(sq);
        }

        if (context.ShouldReportActiveIoTime())
        {
            long start = SystemTimer.NanoTime();
            int ioCompletions = ProcessCompletionsAndHandleOverflow(sq, cq, _completionCallback);
            context.ReportActiveIoTime(SystemTimer.NanoTime() - start);
            return ioCompletions;
        }

        return ProcessCompletionsAndHandleOverflow(sq, cq, _completionCallback);
    }

    internal int SubmitIfFullAndGetRemaining()
    {
        var sq = _ringBuffer.IoUringSubmissionQueue();
        if (sq.Remaining() == 0 && SubmitAndClearNow(sq) == 0)
        {
            throw new InvalidOperationException("Submission queue is full and no submissions were accepted");
        }

        return sq.Remaining();
    }

    private bool NeedSubmit(int sqFlags)
    {
        return _ringBuffer.IoUringSubmissionQueue().Count() > 0 ||
            (sqFlags & (Native.IORING_SQ_CQ_OVERFLOW | Native.IORING_SQ_TASKRUN)) != 0;
    }

    private int ProcessCompletionsAndHandleOverflow(SubmissionQueue sq, CompletionQueue cq,
        CompletionQueue.CompletionCallback callback)
    {
        int ioCompletions = 0;
        for (int i = 0; i < 128; i++)
        {
            long packed = cq.Process(callback);
            int total = (int)(packed >>> 32);
            ioCompletions += (int)packed;
            int sqFlags = sq.Flags();
            if ((sqFlags & Native.IORING_SQ_CQ_OVERFLOW) != 0)
            {
                Logger.Warn("CompletionQueue overflow detected, consider increasing size: {}", cq.RingEntries);
            }

            if (total == 0)
            {
                if (!NeedSubmit(sqFlags))
                {
                    break;
                }

                SubmitAndClearNow0(sq);
            }
        }

        return ioCompletions;
    }

    private int SubmitAndClearNow(SubmissionQueue sq)
    {
        return NeedSubmit(sq.Flags()) ? SubmitAndClearNow0(sq) : 0;
    }

    internal IovArray IovArray()
    {
        if (_iovArray.IsFull())
        {
            SubmitAndClearNow(_ringBuffer.IoUringSubmissionQueue());
            _iovArray.Clear();
        }

        return _iovArray.Next();
    }

    private int SubmitAndClearNow0(SubmissionQueue sq)
    {
        int submitted = sq.SubmitAndGetNow();
        _iovArray.Clear();
        return submitted;
    }

    private static IoUringBufferRing NewBufferRing(SafeFileHandle ringFd, IoUringBufferRingConfig config)
    {
        short size = config.BufferRingSize();
        short id = config.BufferGroupId();
        int flags = config.IsIncremental() ? Native.IOU_PBUF_RING_INC : 0;
        nint address = Native.IoUringRegisterBufRing(ringFd, size, id, flags);
        if (address < 0)
        {
            throw new IOException("ioUringRegisterBufRing", new Win32Exception((int)-address));
        }

        return new IoUringBufferRing(ringFd, address, size, config.BatchSize(), id, config.IsIncremental(),
            config.Allocator(), config.IsBatchAllocation());
    }

    internal IoUringBufferRing FindBufferRing(short bgId)
    {
        if (_registeredIoUringBufferRing.TryGetValue(bgId, out var cached))
        {
            return cached;
        }

        throw new ArgumentException($"Cant find bgId:{bgId}, please register it in ioUringIoHandler");
    }

    private bool Handle(int res, int flags, long udata, UnmanagedMemoryStream extraCqeData)
    {
        try
        {
            if (udata == EVENTFD_TOKEN)
            {
                HandleEventFdRead();
                return false;
            }

            if (udata == RINGFD_TOKEN)
            {
                return false;
            }

            if (udata >= 0)
            {
                HandleFastPath(res, flags, udata, extraCqeData);
                return true;
            }

            HandleSlowPath(res, flags, udata, extraCqeData);
            return true;
        }
        catch (Exception cause)
        {
            HandleLoopException(cause);
            return true;
        }
    }

    private static void HandleLoopException(Exception cause)
    {
        Logger.Warn("Unexpected exception in the IO event loop.", cause);
        try
        {
            Thread.Sleep(100);
        }
        catch (ThreadInterruptedException)
        {
        }
    }

    private void HandleFastPath(int res, int flags, long udata, UnmanagedMemoryStream extraCqeData)
    {
        int id = UserData.DecodeId(udata);
        byte op = UserData.DecodeOp(udata);
        long userData = UserData.DecodeData(udata);
        if (_registrations.TryGetValue(id, out var registration))
        {
            TraceCompletion(id, op, res);
            registration.Handle(res, flags, op, userData, extraCqeData);
        }
        else if (Logger.IsDebugEnabled())
        {
            Logger.Debug("ignoring packed completion for unknown registration (registrationId={}, op={}, userData={}, res={})",
                id, Native.OpToStr(op), userData, res);
        }
    }

    private void HandleSlowPath(int res, int flags, long udata, UnmanagedMemoryStream extraCqeData)
    {
        long sequence = PendingOpMap.TokenSequence(udata);
        int slot = _pendingOps.FindSlot(udata);
        if (slot != -1)
        {
            int id = _pendingOps.RegistrationId(slot);
            _registrations.TryGetValue(id, out var registration);
            byte op = _pendingOps.Op(slot);
            long userData = _pendingOps.UserData(slot);

            // A multishot operation owns the token until its terminal completion.
            if ((flags & Native.IORING_CQE_F_MORE) == 0)
            {
                _pendingOps.Release(slot);
            }

            if (registration != null)
            {
                TraceCompletion(id, op, res);
                registration.Handle(res, flags, op, userData, extraCqeData);
                return;
            }

            if (Logger.IsDebugEnabled())
            {
                Logger.Debug("ignoring slow-path completion for missing registration (registrationId={}, seq={}, op={}, userData={}, res={})",
                    id, sequence, Native.OpToStr(op), userData, res);
            }

            return;
        }

        if (Logger.IsDebugEnabled())
        {
            Logger.Debug("ignoring slow-path completion for unknown sequence (seq={}, res={})", sequence, res);
        }
    }

    private void TraceCompletion(int id, byte op, int res)
    {
        if (Logger.IsTraceEnabled())
        {
            Logger.Trace("completed(ring {}): {}(registrationId={}, res={})",
                _ringBuffer.Fd.DangerousGetHandle(), Native.OpToStr(op), id, res);
        }
    }

    private void HandleEventFdRead()
    {
        _eventFdReadSubmitted = 0;
        if (!_eventFdClosing)
        {
            Volatile.Write(ref _eventFdAsyncNotify, 0);
            SubmitEventFdRead();
        }
    }

    private void SubmitEventFdRead()
    {
        _eventFdReadSubmitted = _ringBuffer.IoUringSubmissionQueue().AddEventFdRead(
            (int)_eventFd.DangerousGetHandle(), _eventFdReadBufAddress, 0, 8, EVENTFD_TOKEN);
    }

    private int SubmitAndWaitWithTimeout(SubmissionQueue sq, bool linkTimeout, long timeoutNanoSeconds)
    {
        if (timeoutNanoSeconds != -1)
        {
            long seconds = Math.Min(timeoutNanoSeconds / 1_000_000_000L, int.MaxValue);
            long nanoSeconds = (int)Math.Max(timeoutNanoSeconds - seconds * 1_000_000_000L, 0);
            Marshal.WriteInt64(_timeoutMemoryAddress, 0, seconds);
            Marshal.WriteInt64(_timeoutMemoryAddress, 8, nanoSeconds);

            if (linkTimeout)
            {
                sq.AddLinkTimeout(_timeoutMemoryAddress, RINGFD_TOKEN);
            }
            else
            {
                sq.AddTimeout(_timeoutMemoryAddress, RINGFD_TOKEN);
            }
        }

        int submitted = sq.SubmitAndGet();
        _iovArray.Clear();
        return submitted;
    }

    public void PrepareToDestroy()
    {
        _shuttingDown = true;
        var cq = _ringBuffer.IoUringCompletionQueue();
        var sq = _ringBuffer.IoUringSubmissionQueue();
        var copy = new List<DefaultIoUringIoRegistration>(_registrations.Values);
        foreach (var registration in copy)
        {
            registration.Close();
        }

        Native.EventFdWrite(_eventFd, 1);

        // On Linux 6.6 a second CQE for a zero-copy send can leave IO_DRAIN
        // waiting even after all operations completed. Count terminal CQEs instead.
        sq.AddNop(_submittedZeroCopy ? (byte)0 : Native.IOSQE_IO_DRAIN, RINGFD_TOKEN);
        sq.SubmitAndGet();

        while (cq.HasCompletions() || (_submittedZeroCopy && copy.Exists(r => r.HasOutstandingCompletions())))
        {
            if (!cq.HasCompletions())
            {
                sq.SubmitAndGet();
            }

            ProcessCompletionsAndHandleOverflow(sq, cq, _completionCallback);
            if (sq.Count() > 0)
            {
                sq.SubmitAndGetNow();
            }
        }
    }

    public void Destroy()
    {
        var sq = _ringBuffer.IoUringSubmissionQueue();
        var cq = _ringBuffer.IoUringCompletionQueue();
        DrainEventFd();
        if (sq.Remaining() < 2)
        {
            sq.Submit();
        }

        sq.AddNop(_submittedZeroCopy ? Native.IOSQE_LINK : (byte)(Native.IOSQE_IO_DRAIN | Native.IOSQE_LINK), RINGFD_TOKEN);
        SubmitAndWaitWithTimeout(sq, true, 200_000_000L);
        cq.Process(_completionCallback);

        foreach (var bufferRing in _registeredIoUringBufferRing.Values)
        {
            bufferRing.Close();
        }

        CompleteRingClose();
    }

    private void DrainEventFd()
    {
        var cq = _ringBuffer.IoUringCompletionQueue();
        var sq = _ringBuffer.IoUringSubmissionQueue();
        _eventFdClosing = true;
        bool eventPending = Interlocked.Exchange(ref _eventFdAsyncNotify, 1) != 0;
        if (eventPending)
        {
            while (_eventFdReadSubmitted == 0)
            {
                SubmitEventFdRead();
                sq.Submit();
            }

            bool eventFdDrained = false;
            bool DrainFdEventCallback(int res, int flags, long udata, UnmanagedMemoryStream extraCqeData)
            {
                if (udata == EVENTFD_TOKEN)
                {
                    eventFdDrained = true;
                }

                return Handle(res, flags, udata, extraCqeData);
            }

            cq.Process(DrainFdEventCallback);
            while (!eventFdDrained)
            {
                sq.SubmitAndGet();
                ProcessCompletionsAndHandleOverflow(sq, cq, DrainFdEventCallback);
            }
        }

        if (_eventFdReadSubmitted != 0)
        {
            sq.AddCancel(_eventFdReadSubmitted, EVENTFD_TOKEN);
            _eventFdReadSubmitted = 0;
            sq.Submit();
        }
    }

    private void CompleteRingClose()
    {
        if (_closeCompleted)
        {
            return;
        }

        _closeCompleted = true;
        _ringBuffer.Close();
        CloseWakeupGate();
        _eventFd.Dispose();
        Marshal.FreeHGlobal(_eventFdReadBufAddress);
        Marshal.FreeHGlobal(_timeoutMemoryAddress);
        _iovArray.Release();
    }

    public IIoRegistration Register(IIoHandle handle)
    {
        if (handle is not IIoUringIoHandle ioHandle)
        {
            throw new ArgumentException($"IoHandle of type {handle?.GetType().Name} not supported");
        }

        if (_shuttingDown)
        {
            throw new InvalidOperationException("IoUringIoHandler is shutting down");
        }

        int startId = _nextRegistrationId;
        var registration = new DefaultIoUringIoRegistration(this, _executor, ioHandle);
        for (;;)
        {
            int id = NextRegistrationId();
            if (_registrations.TryAdd(id, registration))
            {
                registration.SetId(id);
                ioHandle.Registered();
                break;
            }

            if (_nextRegistrationId == startId)
            {
                throw new InvalidOperationException("registration id space exhausted");
            }
        }

        return registration;
    }

    private int NextRegistrationId()
    {
        int id = _nextRegistrationId;
        _nextRegistrationId = id == int.MaxValue ? 1 : id + 1;
        return id;
    }

    private sealed class DefaultIoUringIoRegistration(IoUringIoHandler owner, IThreadAwareExecutor executor,
        IIoUringIoHandle handle) : IIoRegistration
    {
        private int _canceled;
        private readonly IoUringIoEvent _event = new(0, 0, 0, 0L);
        private bool _removeLater;
        private int _outstandingCompletions;
        private int _id;

        internal bool HasOutstandingCompletions()
        {
            return _outstandingCompletions != 0;
        }

        internal void SetId(int id)
        {
            _id = id;
        }

        public long Submit(IIoOps ops)
        {
            var ioOps = (IoUringIoOps)ops;
            if (!IsValid())
            {
                return INVALID_ID;
            }

            if ((ioOps.Flags() & Native.IOSQE_CQE_SKIP_SUCCESS) != 0)
            {
                throw new ArgumentException("IOSQE_CQE_SKIP_SUCCESS not supported");
            }

            long userData = ioOps.UserData();
            if (CanUseFastPath(userData))
            {
                long packedSeq = UserData.Encode(_id, ioOps.Opcode(), (short)userData);
                if (executor.IsExecutorThread(Thread.CurrentThread))
                {
                    SubmitFastPath0(ioOps, packedSeq);
                }
                else
                {
                    executor.Execute(() => SubmitFastPath0(ioOps, packedSeq));
                }

                return packedSeq;
            }

            long token = owner._pendingOps.NextToken();
            if (executor.IsExecutorThread(Thread.CurrentThread))
            {
                SubmitSlowPath0(ioOps, token, userData);
            }
            else
            {
                executor.Execute(() => SubmitSlowPath0(ioOps, token, userData));
            }

            return token;
        }

        private void SubmitFastPath0(IoUringIoOps ioOps, long seq)
        {
            owner._ringBuffer.IoUringSubmissionQueue().EnqueueSqe(ioOps.Opcode(), ioOps.Flags(), ioOps.IoPrio(),
                ioOps.Fd(), ioOps.Union1(), ioOps.Union2(), ioOps.Len(), ioOps.Union3(), seq,
                ioOps.Union4(), ioOps.Personality(), ioOps.Union5(), ioOps.Union6());
            TrackSubmission(ioOps.Opcode());
        }

        private void SubmitSlowPath0(IoUringIoOps ioOps, long token, long userData)
        {
            owner._pendingOps.RegisterNormal(token, _id, ioOps.Opcode(), userData);
            owner._ringBuffer.IoUringSubmissionQueue().EnqueueSqe(ioOps.Opcode(), ioOps.Flags(), ioOps.IoPrio(),
                ioOps.Fd(), ioOps.Union1(), ioOps.Union2(), ioOps.Len(), ioOps.Union3(), token,
                ioOps.Union4(), ioOps.Personality(), ioOps.Union5(), ioOps.Union6());
            TrackSubmission(ioOps.Opcode());
        }

        private void TrackSubmission(byte opcode)
        {
            if (opcode is Native.IORING_OP_SEND_ZC or Native.IORING_OP_SENDMSG_ZC)
            {
                owner._submittedZeroCopy = true;
            }

            _outstandingCompletions++;
        }

        private static bool CanUseFastPath(long userData)
        {
            return unchecked((short)userData) == userData;
        }

        public T Attachment<T>()
        {
            return (T)(object)owner;
        }

        public bool IsValid()
        {
            return Volatile.Read(ref _canceled) == 0;
        }

        public bool Cancel()
        {
            if (Interlocked.CompareExchange(ref _canceled, 1, 0) != 0)
            {
                return false;
            }

            if (executor.IsExecutorThread(Thread.CurrentThread))
            {
                TryRemove();
            }
            else
            {
                executor.Execute(TryRemove);
            }

            return true;
        }

        private void TryRemove()
        {
            if (_outstandingCompletions > 0)
            {
                _removeLater = true;
                return;
            }

            Remove();
        }

        private void Remove()
        {
            owner._registrations.Remove(_id);
            handle.Unregistered();
        }

        internal void Close()
        {
            try
            {
                handle.Close();
            }
            catch (Exception cause)
            {
                Logger.Debug("Exception during closing " + handle, cause);
            }
        }

        internal void Handle(int res, int flags, byte op, long userData, UnmanagedMemoryStream extraCqeData)
        {
            _event.Update(res, flags, op, userData, extraCqeData);
            try
            {
                handle.Handle(this, _event);
            }
            finally
            {
                if ((flags & Native.IORING_CQE_F_MORE) == 0 && --_outstandingCompletions == 0 && _removeLater)
                {
                    _removeLater = false;
                    Remove();
                }
            }
        }
    }

    public void Wakeup()
    {
        if (!_executor.IsExecutorThread(Thread.CurrentThread) && Interlocked.Exchange(ref _eventFdAsyncNotify, 1) == 0)
        {
            int s;
            do
            {
                s = Volatile.Read(ref _wakeupWriters);
                if ((s & WAKEUP_CLOSED) != 0)
                {
                    return;
                }
            } while (Interlocked.CompareExchange(ref _wakeupWriters, s + 1, s) != s);

            try
            {
                Native.EventFdWrite(_eventFd, 1);
            }
            finally
            {
                Interlocked.Decrement(ref _wakeupWriters);
            }
        }
    }

    private void CloseWakeupGate()
    {
        Interlocked.Or(ref _wakeupWriters, WAKEUP_CLOSED);
        while ((Volatile.Read(ref _wakeupWriters) & ~WAKEUP_CLOSED) != 0)
        {
            Thread.SpinWait(1);
        }
    }

    public bool IsCompatible(Type handleType)
    {
        return typeof(IIoUringIoHandle).IsAssignableFrom(handleType);
    }

    public static IIoHandlerFactory NewFactory()
    {
        return NewFactory(new IoUringIoHandlerConfig());
    }

    public static IIoHandlerFactory NewFactory(int ringSize)
    {
        return new Factory(new IoUringIoHandlerConfig().SetRingSize(ringSize));
    }

    public static IIoHandlerFactory NewFactory(IoUringIoHandlerConfig config)
    {
        IoUring.EnsureAvailability();
        return new Factory(ObjectUtil.CheckNotNull(config, nameof(config)).VerifyAndClone());
    }

    private sealed class Factory(IoUringIoHandlerConfig config) : IIoHandlerFactory
    {
        public IIoHandler NewHandler(IThreadAwareExecutor eventLoop)
        {
            return new IoUringIoHandler(eventLoop, config);
        }

        public bool IsChangingThreadSupported()
        {
            return !config.SingleIssuer();
        }
    }
}
