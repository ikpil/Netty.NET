/*
 * Copyright 2021 The Netty Project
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
using System.Collections.Generic;
using System.Threading;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal class OpenSslSessionCache : ISSLSessionCache
{
    private static readonly int DefaultCacheSize = SystemPropertyUtil.GetInt("javax.net.ssl.sessionCacheSize", 20480);
    private readonly OpenSslEngineMap _engines;
    private readonly Dictionary<OpenSslSessionId, LinkedListNode<NativeSslSession>> _sessions = new();
    private readonly LinkedList<NativeSslSession> _order = new();
    private int _maximumCacheSize = DefaultCacheSize >= 0 ? DefaultCacheSize : 20480;
    private int _sessionTimeout = 300;
    private int _sessionCounter;

    internal OpenSslSessionCache(OpenSslEngineMap engines)
    {
        _engines = engines;
    }

    internal void SetSessionTimeout(int seconds)
    {
        if (Interlocked.Exchange(ref _sessionTimeout, seconds) > seconds)
        {
            // Keep expiration order consistent with insertion order.
            Clear();
        }
    }

    internal int GetSessionTimeout()
    {
        return Volatile.Read(ref _sessionTimeout);
    }

    internal void SetSessionCacheSize(int size)
    {
        if (Interlocked.Exchange(ref _maximumCacheSize, size) > size || size == 0)
        {
            Clear();
        }
    }

    internal int GetSessionCacheSize()
    {
        return Volatile.Read(ref _maximumCacheSize);
    }

    protected virtual bool SessionCreated(NativeSslSession session)
    {
        return true;
    }

    protected virtual void SessionRemoved(NativeSslSession session)
    {
    }

    private void ExpungeInvalidSessions()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        while (_order.First != null && !_order.First.Value.IsValid(now))
        {
            RemoveSessionWithId(_order.First.Value.Id);
        }
    }

    public bool SessionCreated(IntPtr ssl, IntPtr sslSession)
    {
        var engine = _engines.Get(ssl);
        if (engine == null)
        {
            return false;
        }

        var session = new NativeSslSession(sslSession, engine.Session, GetSessionTimeout() * 1000L);
        engine.Session.SetSessionDetails(session.CreationTime, session.LastAccessedTime, session.Id,
            session.KeyValueStorage);
        lock (this)
        {
            // Mimic OpenSSL and expunge every 255 new sessions.
            if (++_sessionCounter == 255)
            {
                _sessionCounter = 0;
                ExpungeInvalidSessions();
            }

            if (!SessionCreated(session))
            {
                // Returning false leaves the native reference with OpenSSL.
                session.Close();
                return false;
            }

            if (_sessions.TryGetValue(session.Id, out var node))
            {
                var old = node.Value;
                node.Value = session;
                NotifyRemovalAndFree(old);
            }
            else
            {
                _sessions.Add(session.Id, _order.AddLast(session));
                int maxSize = GetSessionCacheSize();
                if (maxSize >= 0 && _sessions.Count > maxSize)
                {
                    RemoveSessionWithId(_order.First.Value.Id);
                }
            }
        }

        return true;
    }

    public IntPtr GetSession(IntPtr ssl, byte[] sessionId)
    {
        var id = new OpenSslSessionId(sessionId);
        NativeSslSession session;
        lock (this)
        {
            if (!_sessions.TryGetValue(id, out var node))
            {
                return IntPtr.Zero;
            }

            session = node.Value;
            // Acquire the caller's reference before another thread can evict the entry.
            if (!session.IsValid() || !session.UpRef())
            {
                RemoveSessionWithId(id);
                return IntPtr.Zero;
            }

            if (session.ShouldBeSingleUse())
            {
                RemoveSessionWithId(id);
            }
        }

        session.LastAccessedTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _engines.Get(ssl)?.Session.SetSessionDetails(session.CreationTime, session.LastAccessedTime, session.Id,
            session.KeyValueStorage);
        return session.Session;
    }

    internal virtual bool SetSession(SSL.Connection ssl, OpenSslInternalSession session, string host, int port)
    {
        return false;
    }

    internal void RemoveSessionWithId(OpenSslSessionId id)
    {
        lock (this)
        {
            if (_sessions.Remove(id, out var node))
            {
                _order.Remove(node);
                NotifyRemovalAndFree(node.Value);
            }
        }
    }

    internal bool ContainsSessionWithId(OpenSslSessionId id)
    {
        lock (this)
        {
            return _sessions.ContainsKey(id);
        }
    }

    private void NotifyRemovalAndFree(NativeSslSession session)
    {
        SessionRemoved(session);
        session.Free();
    }

    internal NativeSslSession GetSession(OpenSslSessionId id)
    {
        lock (this)
        {
            if (!_sessions.TryGetValue(id, out var node))
            {
                return null;
            }

            if (!node.Value.IsValid())
            {
                RemoveSessionWithId(id);
                return null;
            }

            return node.Value;
        }
    }

    internal List<OpenSslSessionId> GetIds()
    {
        NativeSslSession[] snapshot;
        lock (this)
        {
            snapshot = [.. _order];
        }

        var ids = new List<OpenSslSessionId>(snapshot.Length);
        foreach (var session in snapshot)
        {
            if (session.IsValid())
            {
                ids.Add(session.Id);
            }
        }

        return ids;
    }

    internal virtual void Clear()
    {
        lock (this)
        {
            while (_order.First != null)
            {
                RemoveSessionWithId(_order.First.Value.Id);
            }
        }
    }

    internal sealed class NativeSslSession
    {
        private static readonly ResourceLeakDetector<NativeSslSession> LeakDetector =
            ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<NativeSslSession>(typeof(NativeSslSession));
        private readonly IResourceLeakTracker<NativeSslSession> _leakTracker;
        private readonly long _timeout;
        private volatile bool _valid = true;
        private long _lastAccessedTime;

        internal readonly string PeerHost;
        internal readonly int PeerPort;
        internal readonly IntPtr Session;
        internal readonly OpenSslSessionId Id;
        internal readonly ConcurrentDictionary<string, object> KeyValueStorage;
        internal readonly long CreationTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        internal NativeSslSession(IntPtr session, OpenSslInternalSession source, long timeout)
        {
            PeerHost = source.PeerHost;
            PeerPort = source.PeerPort;
            Session = session;
            Id = new OpenSslSessionId(SSLSession.GetSessionId(session));
            _timeout = timeout;
            _lastAccessedTime = CreationTime;
            KeyValueStorage = source.KeyValueStorage;
            _leakTracker = LeakDetector.Track(this);
        }

        internal long LastAccessedTime
        {
            get => Volatile.Read(ref _lastAccessedTime);
            set => Volatile.Write(ref _lastAccessedTime, value);
        }

        internal bool ShouldBeSingleUse()
        {
            return SSLSession.ShouldBeSingleUse(Session);
        }

        internal bool UpRef()
        {
            return SSLSession.UpRef(Session);
        }

        internal void Free()
        {
            Close();
            SSLSession.Free(Session);
        }

        internal void Close()
        {
            Invalidate();
            _leakTracker?.Close(this);
        }

        internal void Invalidate()
        {
            _valid = false;
        }

        internal bool IsValid(long now)
        {
            return CreationTime + _timeout >= now && _valid;
        }

        internal bool IsValid()
        {
            return IsValid(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public override bool Equals(object obj)
        {
            return obj is NativeSslSession other && Id.Equals(other.Id);
        }

        public override int GetHashCode()
        {
            return Id.GetHashCode();
        }
    }
}
