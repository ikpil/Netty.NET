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

namespace Netty.NET.Handler.Codec.Compression;

/**
 * {@link DeflateOptions} holds {@link #compressionLevel()},
 * {@link #memLevel()} and {@link #windowBits()} for Deflate compression.
 */
// The zlib backend supports only a 15-bit window and memory level 8.
public class DeflateOptions : ICompressionOptions
{

    private readonly int compressionLevel;
    private readonly int windowBits;
    private readonly int memLevel;

    /**
     * @see StandardCompressionOptions#deflate()
     */
    internal static readonly DeflateOptions DEFAULT = new DeflateOptions(
            6, 15, 8
    );

    /**
     * @see StandardCompressionOptions#deflate(int, int, int)
     */
    internal DeflateOptions(int compressionLevel, int windowBits, int memLevel)
    {
        this.compressionLevel = ObjectUtil.CheckInRange(compressionLevel, 0, 9, "compressionLevel");
        this.windowBits = ObjectUtil.CheckInRange(windowBits, 9, 15, "windowBits");
        this.memLevel = ObjectUtil.CheckInRange(memLevel, 1, 9, "memLevel");
    }

    public int CompressionLevel()
    {
        return compressionLevel;
    }

    public int WindowBits()
    {
        return windowBits;
    }

    public int MemLevel()
    {
        return memLevel;
    }
}
