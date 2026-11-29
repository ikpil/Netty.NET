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

namespace Netty.NET.Handler.Codec.Dns;

/**
 * Default {@link DnsOptCookieRecord} implementation.
 */
public sealed class DefaultDnsOptCookieRecord : AbstractDnsOptPseudoRrRecord, IDnsOptCookieRecord
{
    private readonly byte[] clientCookie;

    /**
     * @param maxPayloadSize the suggested maximum UDP payload size in bytes.
     * @param clientCookie the eight-byte client cookie.
     */
    public DefaultDnsOptCookieRecord(int maxPayloadSize, byte[] clientCookie) : base(maxPayloadSize, 0, 0)
    {
        ArgumentNullException.ThrowIfNull(clientCookie);
        if (clientCookie.Length != IDnsOptCookieRecord.ClientCookieLength)
        {
            throw new ArgumentException("The client cookie must be exactly eight bytes.", nameof(clientCookie));
        }

        this.clientCookie = (byte[]) clientCookie.Clone();
    }

    public byte[] ClientCookie()
    {
        return (byte[]) clientCookie.Clone();
    }
}
