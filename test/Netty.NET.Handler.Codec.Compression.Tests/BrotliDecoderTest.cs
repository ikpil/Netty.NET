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
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using SystemBrotliDecoder = System.IO.Compression.BrotliDecoder;
using SystemBrotliEncoder = System.IO.Compression.BrotliEncoder;

namespace Netty.NET.Handler.Codec.Compression.Tests;

// The static @BeforeAll setUp() runs from the static constructor, after the static field initializers (as the Java
// class initializer runs before @BeforeAll), and an exception there fails every test as TypeInitializationException,
// the counterpart of ExceptionInInitializerError, so the try/catch is not repeated.
public class BrotliDecoderTest : IDisposable
{

    private static Random RANDOM;
    private static readonly byte[] BYTES_SMALL = new byte[256];
    private static readonly byte[] BYTES_LARGE = new byte[256 * 1024];
    private static byte[] COMPRESSED_BYTES_SMALL;
    private static byte[] COMPRESSED_BYTES_LARGE;

    static BrotliDecoderTest()
    {
        SetUp();
    }

    private static void SetUp()
    {
        Brotli.EnsureAvailability();

        RANDOM = new Random();
        FillArrayWithCompressibleData(BYTES_SMALL);
        FillArrayWithCompressibleData(BYTES_LARGE);
        COMPRESSED_BYTES_SMALL = Compress(BYTES_SMALL);
        COMPRESSED_BYTES_LARGE = Compress(BYTES_LARGE);
    }

    private static readonly ByteBuf WRAPPED_BYTES_SMALL = Unpooled.UnreleasableBuffer(
            Unpooled.WrappedBuffer(BYTES_SMALL)).AsReadOnly();
    private static readonly ByteBuf WRAPPED_BYTES_LARGE = Unpooled.UnreleasableBuffer(
            Unpooled.WrappedBuffer(BYTES_LARGE)).AsReadOnly();

    private static void FillArrayWithCompressibleData(byte[] array)
    {
        Random rng = new Random(RANDOM.Next());

        for (int i = 0; i < array.Length; i++)
        {
            array[i] = i % 4 != 0 ? (byte) 0 : (byte) rng.Next();
        }
    }

    private static byte[] Compress(byte[] data)
    {
        MemoryStream os = new MemoryStream();
        BrotliStream brotliOs = new BrotliStream(os, new BrotliCompressionOptions { Quality = 11 });
        brotliOs.Write(data);
        brotliOs.Close();

        return os.ToArray();
    }

    private EmbeddedChannel channel;

    public BrotliDecoderTest()
    {
        InitChannel();
    }

    public void Dispose()
    {
        DestroyChannel();
    }

    private void InitChannel()
    {
        channel = new EmbeddedChannel(new BrotliDecoder());
    }

    private void DestroyChannel()
    {
        if (channel != null)
        {
            channel.FinishAndReleaseAll();
            channel = null;
        }
    }

    public static IEnumerable<object[]> SmallData()
    {
        ByteBuf heap = Unpooled.WrappedBuffer(COMPRESSED_BYTES_SMALL);
        ByteBuf direct = Unpooled.DirectBuffer(COMPRESSED_BYTES_SMALL.Length);
        direct.WriteBytes(COMPRESSED_BYTES_SMALL);
        return new[] { new object[] {heap}, new object[] {direct} };
    }

    public static IEnumerable<object[]> LargeData()
    {
        ByteBuf heap = Unpooled.WrappedBuffer(COMPRESSED_BYTES_LARGE);
        ByteBuf direct = Unpooled.DirectBuffer(COMPRESSED_BYTES_LARGE.Length);
        direct.WriteBytes(COMPRESSED_BYTES_LARGE);
        return new[] { new object[] {heap}, new object[] {direct} };
    }

    [Theory]
    [MemberData(nameof(SmallData), DisableDiscoveryEnumeration = true)]
    public void TestDecompressionOfSmallChunkOfData(ByteBuf data)
    {
        TestDecompression(WRAPPED_BYTES_SMALL.Duplicate(), data);
    }

    [Theory]
    [MemberData(nameof(LargeData), DisableDiscoveryEnumeration = true)]
    public void TestDecompressionOfLargeChunkOfData(ByteBuf data)
    {
        TestDecompression(WRAPPED_BYTES_LARGE.Duplicate(), data);
    }

    [Theory]
    [MemberData(nameof(LargeData), DisableDiscoveryEnumeration = true)]
    public void TestDecompressionOfBatchedFlowOfData(ByteBuf data)
    {
        TestDecompressionOfBatchedFlow(WRAPPED_BYTES_LARGE, data);
    }

    [Theory]
    [InlineData(524288, 18, 1000000)]
    [InlineData(524288, 18, 1)]
    [InlineData(100000, 10, 1000000)]
    [InlineData(100000, 10, 1)]
    [InlineData(1048576, 10, 1000000)]
    [InlineData(1048576, 10, 3)]
    public void TestDecompressionOfHighlyCompressibleData(int length, int window, int chunkSize)
    {
        // A long run of zeros can require many windows of output after all input is consumed.
        byte[] compressed = CompressZeros(length, window);
        long decompressedLength = 0;
        for (int i = 0; i < compressed.Length; i += chunkSize)
        {
            int count = Math.Min(chunkSize, compressed.Length - i);
            channel.WriteInbound(Unpooled.WrappedBuffer(compressed, i, count));
            decompressedLength += ReadZeros(channel);
        }

        Assert.False(channel.Finish());
        Assert.Equal(length, decompressedLength);
    }

    [Fact]
    public void TestDecompressionOfTruncatedHighlyCompressibleData()
    {
        const int length = 1048576;
        byte[] compressed = CompressZeros(length, 10);

        channel.WriteInbound(Unpooled.WrappedBuffer(compressed, 0, compressed.Length - 1));
        Assert.True(ReadZeros(channel) < length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TestDecompressionWithNonPositiveDefaultMaxForwardBytes(int defaultMaxForwardBytes)
    {
        const int length = 1048576;
        byte[] compressed = CompressZeros(length, 10);

        DestroyChannel();
        channel = new EmbeddedChannel(new BrotliDecoder(8 * 1024, 0, defaultMaxForwardBytes));
        Assert.True(channel.WriteInbound(Unpooled.WrappedBuffer(compressed)));

        int decompressedLength = 0;
        List<int> outputLengths = new List<int>();
        ByteBuf msg;
        while ((msg = channel.ReadInbound<ByteBuf>()) != null)
        {
            try
            {
                int count = msg.ReadableBytes();
                Assert.InRange(count, 1, BrotliDecoder.DEFAULT_OUTPUT_BUFFER_SIZE);
                Assert.Equal(-1, msg.ForEachByte(value => value == 0));
                decompressedLength += count;
                outputLengths.Add(count);
            }
            finally
            {
                msg.Release();
            }
        }

        Assert.Equal(length, decompressedLength);
        // System.IO.Compression can fill the output buffer across Brotli windows.
        // Compare each forwarded buffer with the corresponding CLR decoder output.
        Assert.Equal(NativeOutputLengths(compressed), outputLengths);
        Assert.False(channel.Finish());
    }

    [Fact]
    public void PartialDecoderOutputRespectsMaxAllocation()
    {
        const int limit = 65536;
        byte[] data = new byte[524288];
        new Random(42).NextBytes(data.AsSpan(0, 33000));
        byte[] compressed = Compress(data);

        DestroyChannel();
        channel = new EmbeddedChannel(BrotliDecoder.NewDecoderWithMaxAllocation(limit));
        Assert.True(channel.WriteInbound(Unpooled.WrappedBuffer(compressed)));

        using var decoded = new MemoryStream();
        ByteBuf msg;

        while ((msg = channel.ReadInbound<ByteBuf>()) != null)
        {
            try
            {
                Assert.InRange(msg.ReadableBytes(), 1, limit);
                msg.ReadBytes(decoded, msg.ReadableBytes());
            }
            finally
            {
                msg.Release();
            }
        }

        Assert.Equal(data, decoded.ToArray());
        Assert.False(channel.Finish());
    }

    internal static byte[] CompressZeros(int length, int window)
    {
        byte[] output = new byte[1024];
        Assert.True(SystemBrotliEncoder.TryCompress(new byte[length], output, out int written, 11, window));
        return output.AsSpan(0, written).ToArray();
    }

    private static long ReadZeros(EmbeddedChannel channel)
    {
        long length = 0;
        ByteBuf output;
        while ((output = channel.ReadInbound<ByteBuf>()) != null)
        {
            try
            {
                Assert.Equal(-1, output.ForEachByte(value => value == 0));
                length += output.ReadableBytes();
            }
            finally
            {
                output.Release();
            }
        }

        return length;
    }

    private static List<int> NativeOutputLengths(ReadOnlySpan<byte> compressed)
    {
        using var decoder = new SystemBrotliDecoder();
        byte[] destination = new byte[BrotliDecoder.DEFAULT_OUTPUT_BUFFER_SIZE];
        List<int> lengths = new List<int>();
        OperationStatus status;
        do
        {
            status = decoder.Decompress(compressed, destination, out int consumed, out int written);
            Assert.True(status == OperationStatus.Done || consumed > 0 || written > 0);
            Assert.NotEqual(OperationStatus.InvalidData, status);
            compressed = compressed.Slice(consumed);
            if (written > 0)
            {
                lengths.Add(written);
            }
        }
        while (status != OperationStatus.Done);

        Assert.True(compressed.IsEmpty);
        return lengths;
    }

    private void TestDecompression(ByteBuf expected, ByteBuf data)
    {
        Assert.True(channel.WriteInbound(data));

        ByteBuf decompressed = ReadDecompressed(channel);
        Assert.Equal(expected, decompressed);

        decompressed.Release();
    }

    private void TestDecompressionOfBatchedFlow(ByteBuf expected, ByteBuf data)
    {
        int compressedLength = data.ReadableBytes();
        Random rng = new Random(RANDOM.Next());
        int written = 0, length = rng.Next(100);
        ByteBuf compressedBuf;

        while (written + length < compressedLength)
        {
            compressedBuf = data.RetainedSlice(written, length);
            channel.WriteInbound(compressedBuf);
            written += length;
            length = rng.Next(100);
        }

        compressedBuf = data.Slice(written, compressedLength - written);
        Assert.True(channel.WriteInbound(compressedBuf.Retain()));

        ByteBuf decompressedBuf = ReadDecompressed(channel);
        Assert.Equal(expected, decompressedBuf);

        decompressedBuf.Release();
        data.Release();
    }

    private static ByteBuf ReadDecompressed(EmbeddedChannel channel)
    {
        CompositeByteBuf decompressed = Unpooled.CompositeBuffer();
        ByteBuf msg;

        while ((msg = channel.ReadInbound<ByteBuf>()) != null)
        {
            decompressed.AddComponent(msg, true);
        }

        return decompressed;
    }
}
