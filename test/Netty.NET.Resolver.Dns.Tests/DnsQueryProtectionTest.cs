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
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Dns;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Resolver.Dns.Tests;

public class DnsQueryProtectionTest : IDisposable
{
    private const string Name = "www.some-long-name.example.com.";
    private readonly IPEndPoint _nameServerAddr = new IPEndPoint(IPAddress.Loopback, 53);
    private readonly IPEndPoint _localAddr = new IPEndPoint(IPAddress.Loopback, 12345);
    private readonly EmbeddedChannel _channel = new EmbeddedChannel();
    private readonly DnsQueryContextManager _manager = new DnsQueryContextManager();

    public void Dispose()
    {
        _channel.FinishAndReleaseAll();
    }

    [Fact]
    public async Task CaseRandomizationSendsRandomizedNameAndAcceptsExactEcho()
    {
        var query = Query(new DnsQueryProtection(true, false));
        Assert.True(string.Equals(Name, query.WireName, StringComparison.OrdinalIgnoreCase));

        await AssertAccepted(query.Context, query.Response, query.Id, query.WireName);
    }

    [Fact]
    public async Task CaseIsIgnoredWithoutRandomization()
    {
        var query = Query(null);
        Assert.Equal(Name, query.WireName);

        await AssertAccepted(query.Context, query.Response, query.Id, Name.ToUpperInvariant());
    }

    [Fact]
    public void RandomizeCaseKeepsPunycodeLabelsAndNonLetters()
    {
        const string punycode = "xn--80ak6aa92e.";
        const string suffix = "Exam-ple1.com.";
        const string original = punycode + suffix;
        bool changed = false;

        for (int i = 0; i < 100; i++)
        {
            string name = DnsQueryProtection.RandomizeCase(new DefaultDnsQuestion(original, DnsRecordType.A)).Name();
            Assert.StartsWith(punycode, name, StringComparison.Ordinal);
            Assert.True(string.Equals(suffix, name[punycode.Length..], StringComparison.OrdinalIgnoreCase), name);
            changed |= !string.Equals(original, name, StringComparison.Ordinal);
        }

        Assert.True(changed);
    }

    [Fact]
    public void CaseRandomizationPreservesQuestionAndPunycode()
    {
        IDnsQuestion question = new DefaultDnsQuestion("alpha.xn--bcher-kva.example.", DnsRecordType.AAAA);
        IDnsQuestion wireQuestion = DnsQueryProtection.RandomizeCase(question);

        Assert.Equal(question, wireQuestion);
        Assert.True(wireQuestion.Name().Contains(".xn--bcher-kva.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CookieIsSentAndEchoIsAccepted()
    {
        var query = Query(new DnsQueryProtection(false, true));
        Assert.NotNull(query.Cookie);
        Assert.Equal(IDnsOptCookieRecord.ClientCookieLength, query.Cookie.Length);

        await AssertAccepted(query.Context, query.Response, query.Id, Name, CookieOption(query.Cookie, 0));
    }

    [Fact]
    public void CookieIsDifferentForEveryQuery()
    {
        DnsQueryProtection protection = new DnsQueryProtection(false, true);
        var first = Query(protection);
        var second = Query(protection);

        Assert.NotNull(first.Cookie);
        Assert.NotNull(second.Cookie);
        Assert.False(first.Cookie.AsSpan().SequenceEqual(second.Cookie));
    }

    [Fact]
    public async Task CookieWithServerCookieIsAccepted()
    {
        var query = Query(new DnsQueryProtection(false, true));
        Assert.NotNull(query.Cookie);

        await AssertAccepted(query.Context, query.Response, query.Id, Name, CookieOption(query.Cookie, 16));
    }

    [Fact]
    public void NoCookieWhenDisabled()
    {
        var query = Query(new DnsQueryProtection(true, false));
        Assert.Null(query.Cookie);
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
        echo.AddRecord(DnsSection.ADDITIONAL,
                new DefaultDnsRawRecord("", DnsRecordType.OPT, 1232, 0, CookieOption(cookie, 0)));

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

    private (DatagramDnsQueryContext Context, Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> Response,
            int Id, string WireName, byte[] Cookie) Query(DnsQueryProtection protection)
    {
        TaskCompletionSource<IAddressedEnvelope<IDnsResponse, IPEndPoint>> promise =
                new TaskCompletionSource<IAddressedEnvelope<IDnsResponse, IPEndPoint>>();
        DatagramDnsQueryContext context = new DatagramDnsQueryContext(_channel, _nameServerAddr, _manager,
                NoopDnsQueryLifecycleObserver.INSTANCE, 4096, true, 5000,
                new DefaultDnsQuestion(Name, DnsRecordType.A), Array.Empty<IDnsRecord>(), promise, null, false,
                protection);
        context.WriteQuery(true);
        DatagramDnsQuery query = _channel.ReadOutbound<DatagramDnsQuery>();
        Assert.NotNull(query);

        try
        {
            byte[] cookie = null;

            for (int i = 0; i < query.Count(DnsSection.ADDITIONAL); i++)
            {
                if (query.RecordAt<IDnsRecord>(DnsSection.ADDITIONAL, i) is IDnsOptCookieRecord record)
                {
                    cookie = record.ClientCookie();
                    break;
                }
            }

            return (context, promise.Task, query.Id(), query.RecordAt<IDnsQuestion>(DnsSection.QUESTION).Name(), cookie);
        }
        finally
        {
            query.Release();
        }
    }

    private async Task AssertAccepted(DatagramDnsQueryContext context,
            Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> result, int id, string questionName,
            ByteBuf cookieOption = null)
    {
        DatagramDnsResponse response = new DatagramDnsResponse(_nameServerAddr, _localAddr, id);
        response.AddRecord(DnsSection.QUESTION, new DefaultDnsQuestion(questionName, DnsRecordType.A));

        if (cookieOption != null)
        {
            response.AddRecord(DnsSection.ADDITIONAL,
                    new DefaultDnsRawRecord("", DnsRecordType.OPT, 4096, 0, cookieOption));
        }

        context.FinishSuccess(response, false);

        Assert.True(result.IsCompletedSuccessfully);
        (await result).Release();
    }

    private static ByteBuf CookieOption(byte[] cookie, int serverCookieLength)
    {
        ByteBuf buffer = Unpooled.Buffer(4 + cookie.Length + serverCookieLength);
        buffer.WriteShort(IDnsOptCookieRecord.OptionCode);
        buffer.WriteShort(cookie.Length + serverCookieLength);
        buffer.WriteBytes(cookie);
        buffer.WriteZero(serverCookieLength);
        return buffer;
    }
}
