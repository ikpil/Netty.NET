/*
 * Copyright 2018 The Netty Project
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
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class ExtendedOpenSslSession : IOpenSslSession
{
    private static readonly string[] LocalSupportedSignatureAlgorithms =
    [
        "SHA512withRSA", "SHA512withECDSA", "SHA384withRSA", "SHA384withECDSA", "SHA256withRSA",
        "SHA256withECDSA", "SHA224withRSA", "SHA224withECDSA", "SHA1withRSA", "SHA1withECDSA", "RSASSA-PSS"
    ];

    private string[] _peerSupportedSignatureAlgorithms;
    private IReadOnlyList<SniServerName> _requestedServerNames;
    private readonly ReferenceCountedOpenSslEngine _engine;
    private readonly SSL.Connection _ssl;
    private readonly OpenSslInternalSession _wrapped;
    private volatile string _namedGroup;
    private volatile int _applicationBufferSize = SslHandler.MAX_PLAINTEXT_LENGTH;

    internal ExtendedOpenSslSession(ReferenceCountedOpenSslEngine engine, SSL.Connection ssl)
    {
        _engine = engine;
        _ssl = ssl;
        _wrapped = ssl.Session;
    }

    internal void SetRequestedServerName(string hostname)
    {
        _requestedServerNames = Array.AsReadOnly(new[] { new SniServerName(hostname) });
    }

    internal IReadOnlyList<SniServerName> GetRequestedServerNames()
    {
        lock (_engine)
        {
            if (_requestedServerNames == null)
            {
                string name = _engine.GetUseClientMode() || _ssl.IsClosed ? null : SSL.GetSniHostname(_ssl);
                if (string.IsNullOrEmpty(name))
                {
                    _requestedServerNames = Array.Empty<SniServerName>();
                }
                else
                {
                    SetRequestedServerName(name);
                }
            }

            return _requestedServerNames;
        }
    }

    internal IReadOnlyList<byte[]> GetStatusResponses()
    {
        lock (_engine)
        {
            if (_engine.GetUseClientMode() && !_ssl.IsClosed && _engine.EnableOcsp)
            {
                byte[] response = SSL.GetOcspResponse(_ssl);
                if (response != null)
                {
                    return Array.AsReadOnly(new[] { response });
                }
            }

            return Array.Empty<byte[]>();
        }
    }

    internal string[] GetLocalSupportedSignatureAlgorithms()
    {
        return (string[])LocalSupportedSignatureAlgorithms.Clone();
    }

    internal string[] GetPeerSupportedSignatureAlgorithms()
    {
        lock (_engine)
        {
            if (_peerSupportedSignatureAlgorithms == null)
            {
                var algorithms = new List<string>();
                if (!_ssl.IsClosed)
                {
                    foreach (string name in SSL.GetSigAlgs(_ssl) ?? [])
                    {
                        string converted = SignatureAlgorithmConverter.ToJavaName(name);
                        if (converted != null && !algorithms.Contains(converted))
                        {
                            algorithms.Add(converted);
                        }
                    }
                }

                _peerSupportedSignatureAlgorithms = algorithms.ToArray();
            }

            return (string[])_peerSupportedSignatureAlgorithms.Clone();
        }
    }

    internal OpenSslSessionId SessionId()
    {
        lock (_engine)
        {
            return _wrapped.SessionId(_ssl);
        }
    }

    internal byte[] GetId()
    {
        return SessionId().CloneBytes();
    }

    public OpenSslSessionContext GetSessionContext()
    {
        return _wrapped.GetSessionContext();
    }

    internal long GetCreationTime()
    {
        lock (_engine)
        {
            return _wrapped.CreationTime;
        }
    }

    internal long GetLastAccessedTime()
    {
        lock (_engine)
        {
            return _wrapped.LastAccessedTime == -1 ? _wrapped.CreationTime : _wrapped.LastAccessedTime;
        }
    }

    internal void SetLastAccessedTime(long time)
    {
        lock (_engine)
        {
            _wrapped.SetLastAccessedTime(time);
        }
    }

    internal void Invalidate()
    {
        lock (_engine)
        {
            _wrapped.Invalidate();
        }
    }

    internal bool IsValid()
    {
        return _wrapped.IsValid();
    }

    internal void PutValue(string name, object value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        var storage = _wrapped.KeyValueStorage;
        object old;
        lock (storage)
        {
            storage.TryGetValue(name, out old);
            storage[name] = value is ISslSessionBindingListener listener ? new Binding(this, listener) : value;
        }

        if (value is ISslSessionBindingListener bound)
        {
            bound.ValueBound(new SslSessionBindingEvent(this, name));
        }

        NotifyUnbound(old, name);
    }

    internal object GetValue(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _wrapped.KeyValueStorage.TryGetValue(name, out object value);
        return value is Binding binding ? binding.Listener : value;
    }

    internal void RemoveValue(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var storage = _wrapped.KeyValueStorage;
        object old;
        lock (storage)
        {
            storage.TryRemove(name, out old);
        }

        NotifyUnbound(old, name);
    }

    internal string[] GetValueNames()
    {
        return [.. _wrapped.KeyValueStorage.Keys];
    }

    private static void NotifyUnbound(object value, string name)
    {
        if (value is Binding binding)
        {
            binding.Listener.ValueUnbound(new SslSessionBindingEvent(binding.Session, name));
        }
    }

    // A resumed session shares the dictionary. Events belong to the session that bound the listener.
    private sealed record Binding(ExtendedOpenSslSession Session, ISslSessionBindingListener Listener);

    internal string GetCipherSuite()
    {
        lock (_engine)
        {
            return _wrapped.CipherSuite ?? SslUtils.INVALID_CIPHER;
        }
    }

    internal string GetProtocol()
    {
        lock (_engine)
        {
            return _wrapped.Protocol ?? (_ssl.IsClosed ? string.Empty : SSL.GetVersion(_ssl));
        }
    }

    internal string GetPeerHost()
    {
        return _wrapped.PeerHost;
    }

    internal int GetPeerPort()
    {
        return _wrapped.PeerPort;
    }

    internal int GetPacketBufferSize()
    {
        // SSL3_RT_MAX_ENCRYPTED_LENGTH includes compression, padding and digest overhead.
        return SslHandler.MAX_PLAINTEXT_LENGTH + 1024 + 256 + 64;
    }

    internal int GetApplicationBufferSize()
    {
        return _applicationBufferSize;
    }

    internal void TryExpandApplicationBufferSize(int packetLengthDataOnly)
    {
        if (packetLengthDataOnly > SslHandler.MAX_PLAINTEXT_LENGTH && _applicationBufferSize != SslHandler.MAX_RECORD_SIZE)
        {
            _applicationBufferSize = SslHandler.MAX_RECORD_SIZE;
        }
    }

    internal void SetNamedGroup(string name)
    {
        _namedGroup = name == null ? null : GroupsConverter.ToOpenSsl(name);
    }

    public string GetNamedGroup()
    {
        return _namedGroup;
    }

    internal ReferenceCountedOpenSslEngine Engine => _engine;

    public bool HasPeerCertificates()
    {
        lock (_engine)
        {
            return _wrapped.PeerCertificates is { Length: > 0 };
        }
    }

    private byte[][] VerifiedPeerCertificates()
    {
        lock (_engine)
        {
            if (_wrapped.PeerCertificates is not { Length: > 0 } certificates)
            {
                throw new SslPeerUnverifiedException("peer not verified");
            }

            return certificates;
        }
    }

    // .NET certificates are disposable. Give each caller independent public-only handles.
    internal X509Certificate2[] GetPeerCertificates()
    {
        return DecodeCertificates<X509Certificate2>(VerifiedPeerCertificates(), bytes => new LazyX509Certificate(bytes));
    }

    internal X509Certificate[] GetPeerCertificateChain()
    {
        return DecodeCertificates<X509Certificate>(VerifiedPeerCertificates(), bytes => new LazyJavaxX509Certificate(bytes));
    }

    internal void SetLocalCertificate(X509Certificate2[] localCertificate)
    {
        _wrapped.SetLocalCertificate(localCertificate);
    }

    internal X509Certificate2[] GetLocalCertificates()
    {
        byte[][] chain = _wrapped.LocalCertificates;
        return chain == null ? null : DecodeCertificates(chain, bytes => X509CertificateLoader.LoadCertificate(bytes));
    }

    private static T[] DecodeCertificates<T>(byte[][] chain, Func<byte[], T> decode) where T : X509Certificate
    {
        var certificates = new T[chain.Length];
        try
        {
            for (int i = 0; i < certificates.Length; i++)
            {
                certificates[i] = decode(chain[i]);
            }

            return certificates;
        }
        catch
        {
            foreach (var certificate in certificates)
            {
                certificate?.Dispose();
            }

            throw;
        }
    }

    internal X500DistinguishedName GetPeerPrincipal()
    {
        using var leaf = new LazyX509Certificate(VerifiedPeerCertificates()[0]);
        return leaf.SubjectName;
    }

    internal X500DistinguishedName GetLocalPrincipal()
    {
        if (_wrapped.LocalCertificates is not { Length: > 0 } chain)
        {
            return null;
        }

        using var leaf = X509CertificateLoader.LoadCertificate(chain[0]);
        return leaf.SubjectName;
    }

    public override bool Equals(object obj)
    {
        return ReferenceEquals(this, obj) || obj is ExtendedOpenSslSession other && SessionId().Equals(other.SessionId());
    }

    public override int GetHashCode()
    {
        return SessionId().GetHashCode();
    }
}
