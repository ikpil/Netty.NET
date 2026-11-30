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
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Dns;

namespace Netty.NET.Resolver.Dns;

/**
 * Adds case randomization and RFC 7873 client cookies to UDP DNS queries.
 */
internal sealed class DnsQueryProtection
{
    private const int MaxCookieServers = 1024;
    private const string AcePrefix = "xn--";
    private readonly HashSet<IPEndPoint> cookieServers;
    private readonly bool _caseRandomizationEnabled;

    internal DnsQueryProtection(bool caseRandomization, bool cookies)
    {
        _caseRandomizationEnabled = caseRandomization;
        cookieServers = cookies ? new HashSet<IPEndPoint>() : null;
    }

    internal bool IsCaseRandomizationEnabled()
    {
        return _caseRandomizationEnabled;
    }

    internal bool IsCookiesEnabled()
    {
        return cookieServers != null;
    }

    internal static IDnsQuestion RandomizeCase(IDnsQuestion question)
    {
        string name = question.Name();
        char[] chars = name.ToCharArray();
        byte[] bits = RandomNumberGenerator.GetBytes((chars.Length + 7) / 8);

        int labelStart = 0;
        while (labelStart < chars.Length)
        {
            int labelEnd = name.IndexOf('.', labelStart);
            if (labelEnd < 0)
            {
                labelEnd = chars.Length;
            }

            // Preserve Punycode labels so they remain valid when converted to ASCII.
            if (!name.AsSpan(labelStart, labelEnd - labelStart).StartsWith(AcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                for (int i = labelStart; i < labelEnd; i++)
                {
                    char c = chars[i];
                    if ((c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') && (bits[i / 8] & (1 << (i % 8))) != 0)
                    {
                        chars[i] = (char) (c ^ 0x20);
                    }
                }
            }

            labelStart = labelEnd + 1;
        }

        return new DefaultDnsQuestion(new string(chars), question.Type(), question.DnsClass());
    }

    internal static byte[] NewClientCookie()
    {
        return RandomNumberGenerator.GetBytes(IDnsOptCookieRecord.ClientCookieLength);
    }

    internal bool ValidateCookie(IPEndPoint server, IDnsResponse response, byte[] cookie)
    {
        CookieStatus status = CheckCookie(response, cookie);
        lock (cookieServers)
        {
            if (status == CookieStatus.Valid && cookieServers.Count < MaxCookieServers)
            {
                cookieServers.Add(server);
            }

            return status == CookieStatus.Valid || (status == CookieStatus.Absent && !cookieServers.Contains(server));
        }
    }

    private enum CookieStatus
    {
        Absent,
        Valid,
        Invalid,
    }

    private static CookieStatus CheckCookie(IDnsResponse response, byte[] clientCookie)
    {
        int count = response.Count(DnsSection.ADDITIONAL);
        for (int i = 0; i < count; i++)
        {
            IDnsRecord record = response.RecordAt<IDnsRecord>(DnsSection.ADDITIONAL, i);
            if (record.Type() == DnsRecordType.OPT)
            {
                // Only the first OPT record is valid (RFC 6891 section 6.1.1).
                return record is IDnsRawRecord raw ? CheckCookie(raw.Content(), clientCookie) : CookieStatus.Invalid;
            }
        }

        return CookieStatus.Absent;
    }

    private static CookieStatus CheckCookie(ByteBuf data, byte[] clientCookie)
    {
        // EDNS options carry a two-byte code and a two-byte length.
        int index = data.ReaderIndex();
        int end = data.WriterIndex();
        CookieStatus status = CookieStatus.Absent;
        Span<byte> echoedCookie = stackalloc byte[IDnsOptCookieRecord.ClientCookieLength];
        while (index < end)
        {
            if (end - index < 4)
            {
                return CookieStatus.Invalid;
            }

            int code = data.GetUnsignedShort(index);
            int length = data.GetUnsignedShort(index + 2);
            index += 4;
            if (end - index < length)
            {
                return CookieStatus.Invalid;
            }

            if (code == IDnsOptCookieRecord.OptionCode)
            {
                // A server cookie, if present, adds eight to 32 bytes after the client cookie.
                int serverCookieLength = length - clientCookie.Length;
                if (status != CookieStatus.Absent ||
                        (serverCookieLength != 0 && (serverCookieLength < 8 || serverCookieLength > 32)))
                {
                    return CookieStatus.Invalid;
                }

                data.GetBytes(index, echoedCookie);
                if (!CryptographicOperations.FixedTimeEquals(echoedCookie, clientCookie))
                {
                    return CookieStatus.Invalid;
                }

                status = CookieStatus.Valid;
            }

            index += length;
        }

        return status;
    }
}
