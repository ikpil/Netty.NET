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

using System;
using System.IO;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Handler.Codec.Http.Multipart;

namespace Netty.NET.Handler.Codec.Http.Tests.Multipart;

// ThreadLocalRandom.nextBytes is Random.Shared.NextBytes (only the size matters).
public class HttpDataTest
{
    private static readonly byte[] BYTES = new byte[64];

    public static TheoryData<IHttpData> Data()
    {
        return new TheoryData<IHttpData>
        {
                new MemoryAttribute("test", 10),
                new MemoryFileUpload("test", "", "text/plain", null, Encoding.UTF8, 10),
                new MixedAttribute("test", 10, -1),
                new MixedFileUpload("test", "", "text/plain", null, Encoding.UTF8, 10, -1),
                new DiskAttribute("test", 10),
                new DiskFileUpload("test", "", "text/plain", null, Encoding.UTF8, 10)
        };
    }

    static HttpDataTest()
    {
        SetUp();
    }

    private static void SetUp()
    {
        Random.Shared.NextBytes(BYTES);
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestAddContentEmptyBuffer(IHttpData httpData)
    {
        ByteBuf content = PooledByteBufAllocator.Default.Buffer();
        httpData.AddContent(content, false);
        Assert.Equal(0, content.RefCnt());
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestCompletedFlagPreservedAfterRetainDuplicate(IHttpData httpData)
    {
        httpData.AddContent(Unpooled.WrappedBuffer(Encoding.UTF8.GetBytes("foo")), false);
        Assert.False(httpData.IsCompleted());
        IHttpData duplicate = (IHttpData) httpData.RetainedDuplicate();
        Assert.False(duplicate.IsCompleted());
        Assert.True(duplicate.Release());
        httpData.AddContent(Unpooled.WrappedBuffer(Encoding.UTF8.GetBytes("bar")), true);
        Assert.True(httpData.IsCompleted());
        duplicate = (IHttpData) httpData.RetainedDuplicate();
        Assert.True(duplicate.IsCompleted());
        Assert.True(duplicate.Release());
    }

    [Fact]
    public void TestAddContentExceedsDefinedSizeDiskFileUpload()
    {
        DoTestAddContentExceedsSize(
                new DiskFileUpload("test", "", "application/json", null, Encoding.UTF8, 10),
                "Out of size: 64 > 10");
    }

    [Fact]
    public void TestAddContentExceedsDefinedSizeMemoryFileUpload()
    {
        DoTestAddContentExceedsSize(
                new MemoryFileUpload("test", "", "application/json", null, Encoding.UTF8, 10),
                "Out of size: 64 > 10");
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestAddContentExceedsMaxSize(IHttpData httpData)
    {
        httpData.SetMaxSize(10);
        DoTestAddContentExceedsSize(httpData, "Size exceed allowed maximum capacity");
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestSetContentExceedsDefinedSize(IHttpData httpData)
    {
        DoTestSetContentExceedsSize(httpData, "Out of size: 64 > 10");
    }

    [Theory]
    [MemberData(nameof(Data))]
    public void TestSetContentExceedsMaxSize(IHttpData httpData)
    {
        httpData.SetMaxSize(10);
        DoTestSetContentExceedsSize(httpData, "Size exceed allowed maximum capacity");
    }

    private static void DoTestAddContentExceedsSize(IHttpData httpData, string expectedMessage)
    {
        ByteBuf content = PooledByteBufAllocator.Default.Buffer();
        content.WriteBytes(BYTES);

        IOException e = Assert.ThrowsAny<IOException>(() => httpData.AddContent(content, false));
        Assert.Equal(expectedMessage, e.Message);

        Assert.Equal(0, content.RefCnt());
    }

    private static void DoTestSetContentExceedsSize(IHttpData httpData, string expectedMessage)
    {
        ByteBuf content = PooledByteBufAllocator.Default.Buffer();
        content.WriteBytes(BYTES);

        IOException e = Assert.ThrowsAny<IOException>(() => httpData.SetContent(content));
        Assert.Equal(expectedMessage, e.Message);

        Assert.Equal(0, content.RefCnt());
    }
}
