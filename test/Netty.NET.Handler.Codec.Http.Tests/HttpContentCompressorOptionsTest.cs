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

using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Compression;
using Netty.NET.Transport.Channels.Embedded;
using Assert = XunitAssertMessages.AssertM;

namespace Netty.NET.Handler.Codec.Http.Tests;

#pragma warning disable xUnit1051 // ch.close() of the source observes no test cancellation.

public class HttpContentCompressorOptionsTest
{

    internal static bool IsBrotiAvailable()
    {
        return Brotli.IsAvailable();
    }

    private sealed class TestCompressor : HttpContentCompressor
    {
        internal TestCompressor(params ICompressionOptions[] compressionOptions) : base(compressionOptions)
        {
        }

        internal string InvokeDetermineEncoding(string acceptEncoding)
        {
            return DetermineEncoding(acceptEncoding);
        }
    }

    [Fact]
    public void TestGetBrTargetContentEncoding()
    {
        TestCompressor compressor = new TestCompressor(
            StandardCompressionOptions.Gzip(),
            StandardCompressionOptions.Deflate(),
            StandardCompressionOptions.Brotli(),
            StandardCompressionOptions.Zstd(),
            StandardCompressionOptions.Snappy()
        );

        string[] tests = {
                // Accept-Encoding -> Content-Encoding
                "", null,
                "*", "br",
                "*;q=0.0", null,
                "br", "br",
                "compress, br;q=0.5", "br",
                "br;q=0.3, gzip;q=0.9", "gzip",
                "br; q=0.5, identity", "br",
                "br; q=0, deflate", "deflate",
        };

        for (int i = 0; i < tests.Length; i += 2)
        {
            string acceptEncoding = tests[i];
            string contentEncoding = tests[i + 1];
            string targetEncoding = compressor.InvokeDetermineEncoding(acceptEncoding);
            Assert.Equal(contentEncoding, targetEncoding);
        }
    }

    [Fact]
    public void TestGetZstdTargetContentEncoding()
    {
        var compressor = new TestCompressor(StandardCompressionOptions.Gzip(), StandardCompressionOptions.Deflate(),
            StandardCompressionOptions.Brotli(), StandardCompressionOptions.Zstd(), StandardCompressionOptions.Snappy());

        string[] tests =
        {
            "", null,
            "*;q=0.0", null,
            "zstd", "zstd",
            "compress, zstd;q=0.5", "zstd",
            "zstd; q=0.5, identity", "zstd",
            "zstd; q=0, deflate", "deflate"
        };

        for (int i = 0; i < tests.Length; i += 2)
        {
            Assert.Equal(tests[i + 1], compressor.InvokeDetermineEncoding(tests[i]));
        }
    }

    [Fact]
    public void TestGetSnappyTargetContentEncoding()
    {
        TestCompressor compressor = new TestCompressor(
                StandardCompressionOptions.Gzip(),
                StandardCompressionOptions.Deflate(),
                StandardCompressionOptions.Brotli(),
                StandardCompressionOptions.Zstd(),
                StandardCompressionOptions.Snappy()
        );

        string[] tests = {
                // Accept-Encoding -> Content-Encoding
                "", null,
                "*;q=0.0", null,
                "snappy", "snappy",
                "compress, snappy;q=0.5", "snappy",
                "snappy; q=0.5, identity", "snappy",
                "snappy; q=0, deflate", "deflate",
        };

        for (int i = 0; i < tests.Length; i += 2)
        {
            string acceptEncoding = tests[i];
            string contentEncoding = tests[i + 1];
            string targetEncoding = compressor.InvokeDetermineEncoding(acceptEncoding);
            Assert.Equal(contentEncoding, targetEncoding);
        }
    }

    [Fact]
    public void TestZstdCompressesTheHttpResponse()
    {
        const string content = "A response split across several independent Zstandard frames.";
        var compressor = new EmbeddedChannel(new HttpContentCompressor(StandardCompressionOptions.Zstd(4, 8, 128)));
        var decompressor = new EmbeddedChannel(new HttpContentDecompressor(0), new HttpObjectAggregator(int.MaxValue));

        try
        {
            IFullHttpRequest request = NewRequest();
            request.Headers().Set(HttpHeaderNames.ACCEPT_ENCODING, "zstd");
            Assert.True(compressor.WriteInbound(request));
            compressor.ReadInbound<IFullHttpRequest>().Release();

            var response = new DefaultFullHttpResponse(HttpVersion.HTTP_1_1, HttpResponseStatus.OK,
                Unpooled.CopiedBuffer(content, Encoding.UTF8));
            Assert.True(compressor.WriteOutbound(response));

            IHttpResponse encoded = compressor.ReadOutbound<IHttpResponse>();
            Assert.Equal("zstd", encoded.Headers().Get(HttpHeaderNames.CONTENT_ENCODING));
            decompressor.WriteInbound(encoded);
            while (compressor.ReadOutbound() is { } part)
            {
                decompressor.WriteInbound(part);
            }

            IFullHttpResponse decoded = decompressor.ReadInbound<IFullHttpResponse>();
            try
            {
                Assert.Equal(content, decoded.Content().ToString(Encoding.UTF8));
                Assert.Null(decoded.Headers().Get(HttpHeaderNames.CONTENT_ENCODING));
            }
            finally
            {
                decoded.Release();
            }
        }
        finally
        {
            compressor.FinishAndReleaseAll();
            decompressor.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void TestAcceptEncodingHttpRequest()
    {
        EmbeddedChannel ch = new EmbeddedChannel(new HttpContentCompressor((ICompressionOptions[]) null));
        ch.WriteInbound(NewRequest());
        IFullHttpRequest fullHttpRequest = ch.ReadInbound<IFullHttpRequest>();
        fullHttpRequest.Release();

        IHttpResponse res = new DefaultHttpResponse(HttpVersion.HTTP_1_1, HttpResponseStatus.OK);
        res.Headers().Set(HttpHeaderNames.TRANSFER_ENCODING, HttpHeaderValues.CHUNKED);
        ch.WriteOutbound(res);

        AssertEncodedResponse(ch);

        Assert.True(ch.CloseAsync().IsCompletedSuccessfully);
    }

    private static void AssertEncodedResponse(EmbeddedChannel ch)
    {
        object o = ch.ReadOutbound();
        Assert.IsAssignableFrom<IHttpResponse>(o);

        AssertEncodedResponse((IHttpResponse) o);
    }

    private static void AssertEncodedResponse(IHttpResponse res)
    {
        Assert.False(res is IHttpContent);
        Assert.Equal("chunked", res.Headers().Get(HttpHeaderNames.TRANSFER_ENCODING));
        Assert.Null(res.Headers().Get(HttpHeaderNames.CONTENT_LENGTH));
        Assert.Equal("br", res.Headers().Get(HttpHeaderNames.CONTENT_ENCODING));
    }

    private static IFullHttpRequest NewRequest()
    {
        IFullHttpRequest req = new DefaultFullHttpRequest(HttpVersion.HTTP_1_1, HttpMethod.GET, "/");
        req.Headers().Set(HttpHeaderNames.ACCEPT_ENCODING, "br, zstd, snappy, gzip, deflate");
        return req;
    }
}
