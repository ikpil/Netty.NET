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
using System.Collections.Generic;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslClientSessionCache : OpenSslSessionCache
{
    private readonly Dictionary<HostPort, HashSet<NativeSslSession>> _sessions = new();

    internal OpenSslClientSessionCache(OpenSslEngineMap engines) : base(engines)
    {
    }

    protected override bool SessionCreated(NativeSslSession session)
    {
        var hostPort = KeyFor(session.PeerHost, session.PeerPort);
        if (hostPort == null)
        {
            return false;
        }

        if (!_sessions.TryGetValue(hostPort, out var sessionsForHost))
        {
            sessionsForHost = new HashSet<NativeSslSession>(4);
            _sessions.Add(hostPort, sessionsForHost);
        }

        sessionsForHost.Add(session);
        return true;
    }

    protected override void SessionRemoved(NativeSslSession session)
    {
        var hostPort = KeyFor(session.PeerHost, session.PeerPort);
        if (hostPort == null)
        {
            return;
        }

        if (_sessions.TryGetValue(hostPort, out var sessionsForHost))
        {
            sessionsForHost.Remove(session);
            if (sessionsForHost.Count == 0)
            {
                _sessions.Remove(hostPort);
            }
        }
    }

    internal override bool SetSession(SSL.Connection ssl, OpenSslInternalSession session, string host, int port)
    {
        var hostPort = KeyFor(host, port);
        if (hostPort == null)
        {
            return false;
        }

        NativeSslSession nativeSslSession = null;
        bool reused;
        bool singleUsed = false;
        lock (this)
        {
            if (!_sessions.TryGetValue(hostPort, out var sessionsForHost))
            {
                return false;
            }

            if (sessionsForHost.Count == 0)
            {
                _sessions.Remove(hostPort);
                return false;
            }

            List<NativeSslSession> toBeRemoved = null;
            foreach (var sslSession in sessionsForHost)
            {
                if (sslSession.IsValid())
                {
                    nativeSslSession = sslSession;
                    break;
                }

                toBeRemoved ??= new List<NativeSslSession>(2);
                toBeRemoved.Add(sslSession);
            }

            if (toBeRemoved != null)
            {
                foreach (var sslSession in toBeRemoved)
                {
                    RemoveSessionWithId(sslSession.Id);
                }
            }

            if (nativeSslSession == null)
            {
                return false;
            }

            // SSL_set_session takes its own reference on success.
            reused = SSL.SetSession(ssl, nativeSslSession.Session);
            if (reused)
            {
                singleUsed = nativeSslSession.ShouldBeSingleUse();
            }
        }

        if (reused)
        {
            if (singleUsed)
            {
                nativeSslSession.Invalidate();
                session.Invalidate();
            }

            nativeSslSession.LastAccessedTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            session.SetSessionDetails(nativeSslSession.CreationTime, nativeSslSession.LastAccessedTime,
                nativeSslSession.Id, nativeSslSession.KeyValueStorage);
        }

        return reused;
    }

    private static HostPort KeyFor(string host, int port)
    {
        return host == null && port < 1 ? null : new HostPort(host, port);
    }

    internal override void Clear()
    {
        lock (this)
        {
            base.Clear();
            _sessions.Clear();
        }
    }

    private sealed class HostPort : IEquatable<HostPort>
    {
        private readonly string _host;
        private readonly int _port;

        internal HostPort(string host, int port)
        {
            _host = host;
            _port = port;
        }

        public bool Equals(HostPort other)
        {
            return other != null && _port == other._port && StringComparer.OrdinalIgnoreCase.Equals(_host, other._host);
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as HostPort);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(_host == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(_host), _port);
        }
    }
}
