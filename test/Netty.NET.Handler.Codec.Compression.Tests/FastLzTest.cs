/*
 * Copyright 2026 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed
 * under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR
 * CONDITIONS OF ANY KIND, either express or implied. See the License for the
 * specific language governing permissions and limitations under the License.
 */

using System.IO;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Compression.Tests;

public class FastLzTest
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5000)]
    [InlineData(65535)]
    [InlineData(131070)]
    public void TestRoundtripWithReaderIndex(int readerIndex)
    {
        // The original Random(42) produces short runs from a small alphabet.
        byte[] data = new byte[4096];
        using Stream source = typeof(FastLzTest).Assembly.GetManifestResourceStream("fastlz-reader-index.bin");
        Assert.NotNull(source);
        source.ReadExactly(data);

        foreach (int level in new[] { FastLz.LEVEL_1, FastLz.LEVEL_2 })
        {
            ByteBuf input = Unpooled.Buffer();
            ByteBuf compressed = Unpooled.Buffer(FastLz.CalculateOutputBufferLength(data.Length));
            ByteBuf decompressed = Unpooled.Buffer(data.Length);
            ByteBuf expected = Unpooled.WrappedBuffer(data);
            try
            {
                input.WriteZero(readerIndex).WriteBytes(data);
                input.ReaderIndex(readerIndex);

                int compressedLength = FastLz.Compress(input, input.ReaderIndex(), data.Length, compressed, 0, level);
                int decompressedLength = FastLz.Decompress(compressed, 0, compressedLength,
                        decompressed, 0, data.Length);

                Assert.Equal(data.Length, decompressedLength);
                decompressed.WriterIndex(decompressedLength);
                Assert.Equal(expected, decompressed);
            }
            finally
            {
                input.Release();
                compressed.Release();
                decompressed.Release();
                expected.Release();
            }
        }
    }
}
