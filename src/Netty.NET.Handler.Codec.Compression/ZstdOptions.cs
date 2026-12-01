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

using Netty.NET.Common.Internal;
using ZstdSharp;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Compression level, block size, and maximum encode buffer size for Zstandard.</summary>
public sealed class ZstdOptions : ICompressionOptions
{
    internal const int DEFAULT_BLOCK_SIZE = 1 << 16;
    internal const int DEFAULT_MAX_ENCODE_SIZE = int.MaxValue;

    internal static readonly ZstdOptions DEFAULT =
        new ZstdOptions(Compressor.DefaultCompressionLevel, DEFAULT_BLOCK_SIZE, DEFAULT_MAX_ENCODE_SIZE);

    private readonly int compressionLevel;
    private readonly int blockSize;
    private readonly int maxEncodeSize;

    internal ZstdOptions(int compressionLevel, int blockSize, int maxEncodeSize)
    {
        this.compressionLevel = ObjectUtil.CheckInRange(compressionLevel,
            Compressor.MinCompressionLevel, Compressor.MaxCompressionLevel, nameof(compressionLevel));
        this.blockSize = ObjectUtil.CheckPositive(blockSize, nameof(blockSize));
        this.maxEncodeSize = ObjectUtil.CheckPositive(maxEncodeSize, nameof(maxEncodeSize));
    }

    public int CompressionLevel()
    {
        return compressionLevel;
    }

    public int BlockSize()
    {
        return blockSize;
    }

    public int MaxEncodeSize()
    {
        return maxEncodeSize;
    }
}
