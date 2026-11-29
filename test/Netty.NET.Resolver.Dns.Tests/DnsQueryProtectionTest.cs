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
using System.Net;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Dns;

namespace Netty.NET.Resolver.Dns.Tests;

public class DnsQueryProtectionTest
{
    [Fact]
    public void CaseRandomizationPreservesQuestionAndPunycode()
    {
        IDnsQuestion question = new DefaultDnsQuestion("alpha.xn--bcher-kva.example.", DnsRecordType.AAAA);
        IDnsQuestion wireQuestion = DnsQueryProtection.RandomizeCase(question);

        Assert.Equal(question, wireQuestion);
        Assert.True(wireQuestion.Name().Contains(".xn--bcher-kva.", StringComparison.Ordinal));
    }

    [Fact]
    public void CookieSupportIsRememberedPerNameserver()
    {
        var protection = new DnsQueryProtection(false, true);
        var server = new IPEndPoint(IPAddress.Loopback, 53);
        var other = new IPEndPoint(IPAddress.Loopback, 5353);
        byte[] cookie = DnsQueryProtection.NewClientCookie();

        IDnsResponse withoutCookie = new DefaultDnsResponse(1);
        IDnsResponse echo = new DefaultDnsResponse(1);
        echo.AddRecord(DnsSection.ADDITIONAL, new DefaultDnsRawRecord("", DnsRecordType.OPT, 1232, 0,
                Unpooled.Buffer(12).WriteShort(IDnsOptCookieRecord.OptionCode).WriteShort(cookie.Length).WriteBytes(cookie)));

        try
        {
            Assert.True(protection.ValidateCookie(server, withoutCookie, cookie));
            Assert.True(protection.ValidateCookie(server, echo, cookie));

            Assert.False(protection.ValidateCookie(server, withoutCookie, cookie));
            Assert.True(protection.ValidateCookie(other, withoutCookie, cookie));

            byte[] differentCookie = (byte[]) cookie.Clone();
            differentCookie[0] ^= 1;
            Assert.False(protection.ValidateCookie(server, echo, differentCookie));
        }
        finally
        {
            echo.Release();
            withoutCookie.Release();
        }
    }
}
