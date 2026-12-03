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
using System.Text;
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

        await AssertAccepted(query, query.WireName);
    }

    [Fact]
    public async Task CaseRandomizationRejectsDifferentCase()
    {
        QueryResult query = Query(new DnsQueryProtection(true, false));

        // Same name but with every letter flipped, so it can never match what was sent.
        AssertRejected(query, SwapCase(query.WireName));
        Assert.NotEqual(Name, query.WireName);
        AssertRejected(query, Name);

        await AssertAccepted(query, query.WireName);
    }

    [Fact]
    public void CaseRandomizationRejectsDifferentName()
    {
        QueryResult query = Query(new DnsQueryProtection(true, false));

        AssertRejected(query, "other.example.com.");
    }

    [Fact]
    public async Task CaseIsIgnoredWithoutRandomization()
    {
        var query = Query(null);
        Assert.Equal(Name, query.WireName);

        await AssertAccepted(query, Name.ToUpperInvariant());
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

        await AssertAccepted(query, Name, CookieOption(query.Cookie, 0));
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

        await AssertAccepted(query, Name, CookieOption(query.Cookie, 16));
    }

    [Fact]
    public async Task CookieMismatchIsRejected()
    {
        QueryResult query = Query(new DnsQueryProtection(false, true));
        byte[] other = (byte[]) query.Cookie.Clone();
        other[0] ^= 1;

        AssertRejected(query, Name, CookieOption(other, 8));
        AssertRejected(query, Name, CookieOption(other, 0));

        // Malformed options.
        ByteBuf truncated = CookieOption(query.Cookie, 0);
        truncated.WriterIndex(truncated.WriterIndex() - 1);
        AssertRejected(query, Name, truncated);
        // A server cookie that is too short.
        AssertRejected(query, Name, CookieOption(query.Cookie, 4));
        // A cookie that is just too short.
        AssertRejected(query, Name, CookieOption(new byte[4], 0));

        await AssertAccepted(query, Name, CookieOption(query.Cookie, 8));
    }

    [Fact]
    public async Task MissingCookieIsAcceptedUntilNameserverSupportedCookies()
    {
        DnsQueryProtection protection = new DnsQueryProtection(false, true);

        // The nameserver is not known to support cookies, so a response without is fine.
        QueryResult first = Query(protection);
        await AssertAccepted(first, Name);

        QueryResult second = Query(protection);
        await AssertAccepted(second, Name, CookieOption(second.Cookie, 8));

        // Now it did, so omitting the cookie must be rejected.
        QueryResult third = Query(protection);
        AssertRejected(third, Name);
        // Also when there is an OPT record but without the cookie.
        AssertRejected(third, Name, Unpooled.EmptyBuffer);

        await AssertAccepted(third, Name, CookieOption(third.Cookie, 8));
    }

    [Fact]
    public async Task BothDefencesCanBeCombined()
    {
        QueryResult query = Query(new DnsQueryProtection(true, true));
        Assert.NotNull(query.Cookie);

        AssertRejected(query, SwapCase(query.WireName), CookieOption(query.Cookie, 8));
        AssertRejected(query, query.WireName, CookieOption(new byte[IDnsOptCookieRecord.ClientCookieLength], 8));

        await AssertAccepted(query, query.WireName, CookieOption(query.Cookie, 8));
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

    private sealed record QueryResult(DatagramDnsQueryContext Context,
            Task<IAddressedEnvelope<IDnsResponse, IPEndPoint>> Response, int Id, string WireName, byte[] Cookie);

    private QueryResult Query(DnsQueryProtection protection)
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

            return new QueryResult(context, promise.Task, query.Id(),
                    query.RecordAt<IDnsQuestion>(DnsSection.QUESTION).Name(), cookie);
        }
        finally
        {
            query.Release();
        }
    }

    private async Task AssertAccepted(QueryResult query, string questionName, ByteBuf cookieOption = null)
    {
        query.Context.FinishSuccess(Response(query.Id, questionName, cookieOption), false);

        Assert.True(query.Response.IsCompletedSuccessfully);
        (await query.Response).Release();
    }

    private void AssertRejected(QueryResult query, string questionName, ByteBuf cookieOption = null)
    {
        query.Context.FinishSuccess(Response(query.Id, questionName, cookieOption), false);

        if (query.Response.IsCompletedSuccessfully)
        {
            query.Response.GetAwaiter().GetResult().Release();
        }

        Assert.False(query.Response.IsCompleted);
    }

    private DatagramDnsResponse Response(int id, string questionName, ByteBuf cookieOption)
    {
        DatagramDnsResponse response = new DatagramDnsResponse(_nameServerAddr, _localAddr, id);
        response.AddRecord(DnsSection.QUESTION, new DefaultDnsQuestion(questionName, DnsRecordType.A));

        if (cookieOption != null)
        {
            response.AddRecord(DnsSection.ADDITIONAL,
                    new DefaultDnsRawRecord("", DnsRecordType.OPT, 4096, 0, cookieOption));
        }

        return response;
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

    private static string SwapCase(string name)
    {
        StringBuilder swapped = new StringBuilder(name.Length);

        foreach (char character in name)
        {
            swapped.Append(char.IsUpper(character) ? char.ToLowerInvariant(character) :
                    char.ToUpperInvariant(character));
        }

        return swapped.ToString();
    }
}
