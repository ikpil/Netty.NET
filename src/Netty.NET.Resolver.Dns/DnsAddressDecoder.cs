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
using System.Net;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Dns;

namespace Netty.NET.Resolver.Dns;

/**
 * Decodes an {@link InetAddress} from an A or AAAA {@link DnsRawRecord}.
 */
// IPAddress cannot store the original DNS hostname alongside the decoded address.
internal static class DnsAddressDecoder
{

    private const int INADDRSZ4 = 4;
    private const int INADDRSZ6 = 16;

    /**
     * Decodes an {@link InetAddress} from an A or AAAA {@link DnsRawRecord}.
     *
     * @param record the {@link DnsRecord}, most likely a {@link DnsRawRecord}
     * @param name the host name of the decoded address
     * @param decodeIdn whether to convert {@code name} to a unicode host name
     *
     * @return the {@link InetAddress}, or {@code null} if {@code record} is not a {@link DnsRawRecord} or
     *         its content is malformed
     */
    internal static IPAddress DecodeAddress(IDnsRecord record, string name, bool decodeIdn)
    {
        if (!(record is IDnsRawRecord))
        {
            return null;
        }

        ByteBuf content = ((IByteBufHolder) record).Content();
        int contentLen = content.ReadableBytes();
        if (contentLen != INADDRSZ4 && contentLen != INADDRSZ6)
        {
            return null;
        }

        byte[] addrBytes = new byte[contentLen];
        content.GetBytes(content.ReaderIndex(), addrBytes);

        try
        {
            return new IPAddress(addrBytes);
        }
        catch (ArgumentException e)
        {
            // Should never reach here.
            throw new InvalidOperationException("Failed to decode address \"" + name + '"', e);
        }
    }
}
