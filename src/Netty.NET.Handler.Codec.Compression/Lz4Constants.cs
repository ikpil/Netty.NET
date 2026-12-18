/*
 * Copyright 2014 The Netty Project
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

namespace Netty.NET.Handler.Codec.Compression;

internal static class Lz4Constants
{
    internal const long MagicNumber = 0x4C5A34426C6F636B; // LZ4Block
    internal const int HeaderLength = 8 + 1 + 4 + 4 + 4;
    internal const int TokenOffset = 8;
    internal const int CompressedLengthOffset = TokenOffset + 1;
    internal const int DecompressedLengthOffset = CompressedLengthOffset + 4;
    internal const int ChecksumOffset = DecompressedLengthOffset + 4;

    internal const int CompressionLevelBase = 10;
    internal const int MinBlockSize = 64;
    internal const int MaxBlockSize = 1 << (CompressionLevelBase + 0x0F);
    internal const int DefaultBlockSize = 1 << 16;
    internal const int BlockTypeNonCompressed = 0x10;
    internal const int BlockTypeCompressed = 0x20;
    internal const int DefaultSeed = unchecked((int)0x9747b28c);
}
