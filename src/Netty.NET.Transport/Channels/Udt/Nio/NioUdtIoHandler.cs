/*
 * Copyright 2013 The Netty Project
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
using System.Threading;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels.Nio;

namespace Netty.NET.Transport.Channels.Udt.Nio;

// UDT ids are not system socket descriptors. Only UDT's selector can poll them.
internal sealed class NioUdtIoHandler(TypeUdt type) : IIoHandler
{
    internal sealed class Factory(TypeUdt type) : IIoHandlerFactory
    {
        public IIoHandler NewHandler(IThreadAwareExecutor ioExecutor)
        {
            return new NioUdtIoHandler(type);
        }
    }

    internal sealed record Ready(int Ops) : IIoEvent;

    private readonly AutoResetEvent _wakeup = new(false);
    private readonly Dictionary<int, Registration> _registrations = new();
    private readonly Dictionary<Registration, int> _selected = new();
    private readonly int _poller = SocketUdt.Check(SocketUdt.Poller());
    private int[] _read = new int[16];
    private int[] _write = new int[16];
    private int _interested;

    public bool IsCompatible(Type handleType)
    {
        return typeof(AbstractNioUdtChannel).IsAssignableFrom(handleType);
    }

    public IIoRegistration Register(IIoHandle handle)
    {
        if (handle is not AbstractNioUdtChannel channel || channel.TransportType != type)
        {
            throw new ArgumentException("The UDT channel and selector must use the same socket type.", nameof(handle));
        }

        var registration = new Registration(this, channel);
        _registrations.Add(channel.Socket.Id, registration);
        handle.Registered();
        return registration;
    }

    public int Run(IIoHandlerContext context)
    {
        int delay = 0;
        if (context.CanBlock())
        {
            long nanos = context.DelayNanos(SystemTimer.NanoTime());
            delay = nanos == long.MaxValue ? Timeout.Infinite :
                    (int)Math.Clamp(nanos / 1_000_000, 0, int.MaxValue);
        }

        if (_interested == 0)
        {
            _wakeup.WaitOne(delay);
            return 0;
        }

        if (_read.Length < _registrations.Count)
        {
            _read = new int[_registrations.Count * 2];
            _write = new int[_read.Length];
        }

        // SelectorUDT uses a 10 ms maximum native wait so wakeup can interrupt selection.
        int millis = delay == Timeout.Infinite ? 10 : Math.Min(delay, 10);
        int readers = _read.Length;
        int writers = _write.Length;
        int count = SocketUdt.Check(SocketUdt.Wait(_poller, _read, ref readers, _write, ref writers, millis));
        if (count == 0)
        {
            return 0;
        }

        _selected.Clear();
        for (int i = 0; i < readers; i++)
        {
            if (_registrations.TryGetValue(_read[i], out var registration))
            {
                _selected[registration] = 1;
            }
        }

        for (int i = 0; i < writers; i++)
        {
            if (_registrations.TryGetValue(_write[i], out var registration))
            {
                _selected[registration] = _selected.GetValueOrDefault(registration) | 2;
            }
        }

        foreach (var (registration, ready) in _selected)
        {
            if (registration.IsValid())
            {
                int ops = registration.Ops & ready;
                if (ops != 0)
                {
                    ((IIoHandle)registration.Channel).Handle(registration, new Ready(ops));
                }
                else if (SocketUdt.IsBroken(registration.Channel.Socket) != 0)
                {
                    ((IIoHandle)registration.Channel).Handle(registration, new Ready(4));
                }
            }
        }

        _selected.Clear();
        return count;
    }

    public void Wakeup()
    {
        _wakeup.Set();
    }

    public void PrepareToDestroy()
    {
        foreach (Registration registration in new List<Registration>(_registrations.Values))
        {
            ((IIoHandle)registration.Channel).Close();
        }
    }

    public void Destroy()
    {
        SocketUdt.Release(_poller);
        _wakeup.Dispose();
    }

    private sealed class Registration(NioUdtIoHandler owner, AbstractNioUdtChannel channel) : IIoRegistration
    {
        internal readonly AbstractNioUdtChannel Channel = channel;
        internal int Ops;
        private bool _valid = true;

        public T Attachment<T>()
        {
            return default;
        }

        public long Submit(IIoOps ops)
        {
            if (!_valid)
            {
                return 0;
            }

            int mask = ((NioIoOps)ops).Value();
            int next = (NioIoOps.READ.IsIncludedIn(mask) || NioIoOps.ACCEPT.IsIncludedIn(mask) ? 1 : 0) |
                    (NioIoOps.WRITE.IsIncludedIn(mask) || NioIoOps.CONNECT.IsIncludedIn(mask) ? 2 : 0);
            if (Ops != next)
            {
                if (Ops != 0)
                {
                    SocketUdt.Check(SocketUdt.Interest(owner._poller, Channel.Socket.Id, 0));
                    owner._interested--;
                    Ops = 0;
                }

                if (next != 0)
                {
                    SocketUdt.Check(SocketUdt.Interest(owner._poller, Channel.Socket.Id, next));
                    owner._interested++;
                    Ops = next;
                }
            }

            return 1;
        }

        public bool IsValid()
        {
            return _valid;
        }

        public bool Cancel()
        {
            if (!_valid)
            {
                return false;
            }

            _valid = false;
            if (Ops != 0)
            {
                SocketUdt.Interest(owner._poller, Channel.Socket.Id, 0);
                owner._interested--;
            }

            owner._registrations.Remove(Channel.Socket.Id);
            ((IIoHandle)Channel).Unregistered();
            return true;
        }
    }
}
