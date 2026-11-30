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
using System.Globalization;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using static Netty.NET.Handler.Codec.Http2.Tests.DefaultHttp2HeadersTest;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class ReadOnlyHttp2HeadersTest
{
    [Fact]
    public void NotKeyValuePairThrows()
    {
        Assert.ThrowsAny<ArgumentException>(() => ReadOnlyHttp2Headers.Trailers(false, new AsciiString[] { null }));
    }

    [Fact]
    public void NullTrailersNotAllowed()
    {
        Assert.ThrowsAny<NullReferenceException>(() => ReadOnlyHttp2Headers.Trailers(false, (AsciiString[]) null));
    }

    [Fact]
    public void NullHeaderNameNotChecked()
    {
        ReadOnlyHttp2Headers.Trailers(false, null, null);
    }

    [Fact]
    public void NullHeaderNameValidated()
    {
        Assert.ThrowsAny<Http2Exception>(() => ReadOnlyHttp2Headers.Trailers(true, null, new AsciiString("foo")));
    }

    [Fact]
    public void PseudoHeaderNotAllowedAfterNonPseudoHeaders()
    {
        Assert.ThrowsAny<ArgumentException>(() =>
                ReadOnlyHttp2Headers.Trailers(true, new AsciiString(":scheme"), new AsciiString("foo"),
                        new AsciiString("othername"), new AsciiString("goo"),
                        new AsciiString(":path"), new AsciiString("val")));
    }

    [Fact]
    public void NullValuesAreNotAllowed()
    {
        Assert.ThrowsAny<ArgumentException>(() => ReadOnlyHttp2Headers.Trailers(true, new AsciiString("foo"), null));
    }

    [Fact]
    public void IllegalValuesAreNotAllowed()
    {
        Assert.ThrowsAny<ArgumentException>(
            () => ReadOnlyHttp2Headers.Trailers(true, new AsciiString("foo"), new AsciiString("ba\nr")));
    }

    [Fact]
    public void EmptyHeaderNameAllowed()
    {
        ReadOnlyHttp2Headers.Trailers(false, AsciiString.EMPTY_STRING, new AsciiString("foo"));
    }

    [Fact]
    public void TestPseudoHeadersMustComeFirstWhenIteratingServer()
    {
        IHttp2Headers headers = NewServerHeaders();
        VerifyPseudoHeadersFirst(headers);
    }

    [Fact]
    public void TestPseudoHeadersMustComeFirstWhenIteratingClient()
    {
        IHttp2Headers headers = NewClientHeaders();
        VerifyPseudoHeadersFirst(headers);
    }

    [Fact]
    public void TestIteratorReadOnlyClient()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorReadOnly(NewClientHeaders()));
    }

    [Fact]
    public void TestIteratorReadOnlyServer()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorReadOnly(NewServerHeaders()));
    }

    [Fact]
    public void TestIteratorReadOnlyTrailers()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorReadOnly(NewTrailers()));
    }

    [Fact]
    public void TestIteratorEntryReadOnlyClient()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorEntryReadOnly(NewClientHeaders()));
    }

    [Fact]
    public void TestIteratorEntryReadOnlyServer()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorEntryReadOnly(NewServerHeaders()));
    }

    [Fact]
    public void TestIteratorEntryReadOnlyTrailers()
    {
        Assert.ThrowsAny<NotSupportedException>(() => TestIteratorEntryReadOnly(NewTrailers()));
    }

    [Fact]
    public void TestSize()
    {
        IHttp2Headers headers = NewTrailers();
        Assert.Equal(OtherHeaders().Length / 2, headers.Size());
    }

    [Fact]
    public void TestIsNotEmpty()
    {
        IHttp2Headers headers = NewTrailers();
        Assert.False(headers.IsEmpty());
    }

    [Fact]
    public void TestIsEmpty()
    {
        IHttp2Headers headers = ReadOnlyHttp2Headers.Trailers(false);
        Assert.True(headers.IsEmpty());
    }

    [Fact]
    public void TestContainsName()
    {
        IHttp2Headers headers = NewClientHeaders();
        Assert.True(headers.Contains(Cs("Name1")));
        Assert.True(headers.Contains(IHttp2Headers.PseudoHeaderName.PATH.Value()));
        Assert.False(headers.Contains(IHttp2Headers.PseudoHeaderName.STATUS.Value()));
        Assert.False(headers.Contains(Cs("a missing header")));
    }

    [Fact]
    public void TestContainsNameAndValue()
    {
        IHttp2Headers headers = NewClientHeaders();
        Assert.True(headers.Contains(Cs("Name1"), Cs("value1")));
        Assert.False(headers.Contains(Cs("Name1"), Cs("Value1")));
        Assert.True(headers.Contains(Cs("name2"), Cs("Value2"), true));
        Assert.False(headers.Contains(Cs("name2"), Cs("Value2"), false));
        Assert.True(headers.Contains(IHttp2Headers.PseudoHeaderName.PATH.Value(), Cs("/foo")));
        Assert.False(headers.Contains(IHttp2Headers.PseudoHeaderName.STATUS.Value(), Cs("200")));
        Assert.False(headers.Contains(Cs("a missing header"), Cs("a missing value")));
    }

    [Fact]
    public void TestContainsFloat()
    {
        AsciiString name = AsciiString.Cached("float");
        IHttp2Headers headers = ReadOnlyHttp2Headers.Trailers(true,
                name, AsciiString.Cached("1.5"),
                name, AsciiString.Cached("0.1"));

        Assert.True(headers.ContainsFloat(name, 1.5f));
        Assert.True(headers.ContainsFloat(name, 0.1f));
        Assert.False(headers.ContainsFloat(name, 2.0f));
        Assert.False(headers.ContainsFloat(Cs("missing"), 1.5f));
    }

    [Fact]
    public void TestContainsTimeMillis()
    {
        const long millis = 784111777000L;
        AsciiString date = AsciiString.Cached("date");
        AsciiString epochMillis = AsciiString.Cached("x-epoch-millis");
        IHttp2Headers headers = ReadOnlyHttp2Headers.ServerHeaders(true, AsciiString.Cached("200"),
                date, AsciiString.Cached("Sun, 06 Nov 1994 08:49:37 GMT"),
                epochMillis, AsciiString.Cached(millis.ToString(CultureInfo.InvariantCulture)));

        Assert.Equal(millis, headers.GetTimeMillis(date));
        Assert.True(headers.ContainsTimeMillis(date, millis));
        Assert.False(headers.ContainsTimeMillis(date, millis + 1000));
        Assert.False(headers.ContainsTimeMillis(epochMillis, millis));
    }

    [Fact]
    public void TestGet()
    {
        IHttp2Headers headers = NewClientHeaders();
        Assert.True(AsciiString.ContentEqualsIgnoreCase(Cs("value1"), headers.Get(Cs("Name1"))));
        Assert.True(AsciiString.ContentEqualsIgnoreCase(Cs("/foo"),
                   headers.Get(IHttp2Headers.PseudoHeaderName.PATH.Value())));
        Assert.Null(headers.Get(IHttp2Headers.PseudoHeaderName.STATUS.Value()));
        Assert.Null(headers.Get(Cs("a missing header")));
    }

    [Fact]
    public void TestClientOtherValueIterator()
    {
        TestValueIteratorSingleValue(NewClientHeaders(), Cs("name2"), Cs("value2"));
    }

    [Fact]
    public void TestClientPsuedoValueIterator()
    {
        TestValueIteratorSingleValue(NewClientHeaders(), Cs(":path"), Cs("/foo"));
    }

    [Fact]
    public void TestServerPsuedoValueIterator()
    {
        TestValueIteratorSingleValue(NewServerHeaders(), Cs(":status"), Cs("200"));
    }

    [Fact]
    public void TestEmptyValueIterator()
    {
        IHttp2Headers headers = NewServerHeaders();
        IIterator<ICharSequence> itr = headers.ValueIterator(Cs("foo"));
        Assert.False(itr.HasNext());
        Assert.ThrowsAny<InvalidOperationException>(() => itr.Next());
    }

    [Fact]
    public void TestIteratorMultipleValues()
    {
        IHttp2Headers headers = ReadOnlyHttp2Headers.ServerHeaders(false, new AsciiString("200"),
                new AsciiString("name2"), new AsciiString("value1"),
                new AsciiString("name1"), new AsciiString("value2"),
                new AsciiString("name2"), new AsciiString("value3"));
        IIterator<ICharSequence> itr = headers.ValueIterator(Cs("name2"));
        Assert.True(itr.HasNext());
        Assert.True(AsciiString.ContentEqualsIgnoreCase(Cs("value1"), itr.Next()));
        Assert.True(itr.HasNext());
        Assert.True(AsciiString.ContentEqualsIgnoreCase(Cs("value3"), itr.Next()));
        Assert.False(itr.HasNext());
    }

    [Fact]
    public void TestGetNotConvertible()
    {
        AsciiString notANumber = new AsciiString("not-a-number");
        AsciiString empty = new AsciiString("empty");
        IHttp2Headers headers = ReadOnlyHttp2Headers.Trailers(false,
                notANumber, new AsciiString("not a number"),
                empty, AsciiString.EMPTY_STRING);

        Assert.Null(headers.GetByte(notANumber));
        Assert.Equal((sbyte) -1, headers.GetByte(notANumber, -1));

        Assert.Null(headers.GetChar(empty));
        Assert.Equal('x', headers.GetChar(empty, 'x'));

        Assert.Null(headers.GetShort(notANumber));
        Assert.Equal((short) -1, headers.GetShort(notANumber, -1));

        Assert.Null(headers.GetInt(notANumber));
        Assert.Equal(-1, headers.GetInt(notANumber, -1));

        Assert.Null(headers.GetLong(notANumber));
        Assert.Equal(-1L, headers.GetLong(notANumber, -1));

        Assert.Null(headers.GetFloat(notANumber));
        Assert.Equal(-1f, headers.GetFloat(notANumber, -1));

        Assert.Null(headers.GetDouble(notANumber));
        Assert.Equal(-1d, headers.GetDouble(notANumber, -1));
    }

    private static void TestValueIteratorSingleValue(IHttp2Headers headers, ICharSequence name, ICharSequence value)
    {
        IIterator<ICharSequence> itr = headers.ValueIterator(name);
        Assert.True(itr.HasNext());
        Assert.True(AsciiString.ContentEqualsIgnoreCase(value, itr.Next()));
        Assert.False(itr.HasNext());
    }

    private static void TestIteratorReadOnly(IHttp2Headers headers)
    {
        IIterator<IEntry<ICharSequence, ICharSequence>> itr = headers.Iterator();
        Assert.True(itr.HasNext());
        itr.Remove();
    }

    private static void TestIteratorEntryReadOnly(IHttp2Headers headers)
    {
        IIterator<IEntry<ICharSequence, ICharSequence>> itr = headers.Iterator();
        Assert.True(itr.HasNext());
        itr.Next().SetValue(Cs("foo"));
    }

    private static ReadOnlyHttp2Headers NewServerHeaders()
    {
        return ReadOnlyHttp2Headers.ServerHeaders(false, new AsciiString("200"), OtherHeaders());
    }

    private static ReadOnlyHttp2Headers NewClientHeaders()
    {
        return ReadOnlyHttp2Headers.ClientHeaders(false, new AsciiString("meth"), new AsciiString("/foo"),
                new AsciiString("schemer"), new AsciiString("respect_my_authority"), OtherHeaders());
    }

    private static ReadOnlyHttp2Headers NewTrailers()
    {
        return ReadOnlyHttp2Headers.Trailers(false, OtherHeaders());
    }

    private static AsciiString[] OtherHeaders()
    {
        return new AsciiString[] {
                new AsciiString("name1"), new AsciiString("value1"),
                new AsciiString("name2"), new AsciiString("value2"),
                new AsciiString("name3"), new AsciiString("value3")
        };
    }

    private static ICharSequence Cs(string s)
    {
        return new StringCharSequence(s);
    }
}
