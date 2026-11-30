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

using System.Security.Cryptography.X509Certificates;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Codec.Quic;

/**
 * Special {@link SslContext} that can be used for {@code QUIC}.
 */
// The ALPN list of a server listener (QuicListenerOptions.ApplicationProtocols, needed before any connection) is
// ApplicationProtocolNegotiator().Protocols() of the context, and isClient() selects the options type.
public abstract class QuicSslContext : SslContext
{

    public abstract QuicSslEngine NewEngine(IByteBufAllocator alloc);

    public abstract QuicSslEngine NewEngine(IByteBufAllocator alloc, string peerHost, int peerPort);

    public abstract IQuicSslSessionContext SessionContext();

    internal static X509Certificate2[] ToX509Certificates0(IOStream stream)
    {
        return SslContext.ToX509Certificates(stream);
    }
}
