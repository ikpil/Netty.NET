/*
 * Copyright 2016 The Netty Project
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
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslInternalSession
{
    private readonly OpenSslSessionContext _context;
    internal string PeerHost { get; }
    internal int PeerPort { get; }
    internal bool Valid { get; private set; } = true;
    internal OpenSslSessionId Id { get; private set; } = OpenSslSessionId.NULL_ID;
    internal long CreationTime { get; private set; }
    internal long LastAccessedTime { get; private set; } = -1;

    internal OpenSslSessionContext GetSessionContext()
    {
        return _context;
    }

    internal OpenSslSessionId SessionId(SSL.Connection ssl)
    {
        lock (this)
        {
            if (ReferenceEquals(Id, OpenSslSessionId.NULL_ID) && !ssl.IsClosed)
            {
                byte[] id = SSL.GetSessionId(ssl);
                if (id != null)
                {
                    Id = new OpenSslSessionId(id);
                }
            }

            return Id;
        }
    }

    internal void SetLastAccessedTime(long time)
    {
        LastAccessedTime = time;
    }

    internal bool IsValid()
    {
        lock (this)
        {
            return Valid || _context?.IsInCache(Id) == true;
        }
    }

    internal ConcurrentDictionary<string, object> KeyValueStorage { get; private set; } = new();

    internal OpenSslInternalSession(OpenSslSessionContext context, string peerHost, int peerPort)
    {
        _context = context;
        PeerHost = peerHost;
        PeerPort = peerPort;
    }

    internal string CipherSuite { get; private set; }
    internal string Protocol { get; private set; }
    internal byte[][] PeerCertificates { get; private set; }
    internal volatile byte[][] LocalCertificates;

    internal void SetLocalCertificate(X509Certificate2[] chain)
    {
        LocalCertificates = chain == null ? null : Array.ConvertAll(chain, cert => cert.RawData);
    }

    internal void HandshakeFinished(byte[] id, string cipher, string protocol, byte[] peerCertificate,
        byte[][] peerCertificateChain, long creationTime, bool clientMode)
    {
        lock (this)
        {
            if (ReferenceEquals(Id, OpenSslSessionId.NULL_ID))
            {
                Id = id == null ? OpenSslSessionId.NULL_ID : new OpenSslSessionId(id);
                CreationTime = LastAccessedTime = creationTime;
            }

            CipherSuite = ReferenceCountedOpenSslEngine.ToJavaCipherSuite(cipher, protocol);
            Protocol = protocol;
            // SSL_get_peer_cert_chain excludes the leaf on the server side.
            PeerCertificates = clientMode ? peerCertificateChain ?? []
                : peerCertificate is not { Length: > 0 } ? [] : [peerCertificate, .. peerCertificateChain ?? []];
        }
    }

    internal void PrepareHandshake()
    {
        KeyValueStorage.Clear();
    }

    internal void Invalidate()
    {
        lock (this)
        {
            Valid = false;
            _context?.RemoveFromCache(Id);
        }
    }

    internal void SetSessionDetails(long creationTime, long lastAccessedTime, OpenSslSessionId id,
        ConcurrentDictionary<string, object> keyValueStorage)
    {
        lock (this)
        {
            if (ReferenceEquals(Id, OpenSslSessionId.NULL_ID))
            {
                Id = id;
                CreationTime = creationTime;
                LastAccessedTime = lastAccessedTime;
                KeyValueStorage = keyValueStorage;
            }
        }
    }
}
