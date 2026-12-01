/*
 * Copyright 2024 The Netty Project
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
using Netty.NET.Buffer;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Netty.NET.Handler.Codec.Compression;

internal sealed class ZstdDecompressionContext : IDisposable
{
    private const uint FRAME_MAGIC = 0xFD2FB528;
    private const uint SKIPPABLE_FRAME_MAGIC = 0x184D2A50;
    private const int BLOCK_HEADER_SIZE = 3;

    private readonly Decompressor decoder;
    private long pendingSegmentBytes;
    private bool readingBlocks;
    private bool hasChecksum;
    private bool drain;
    private bool frameComplete = true;

    internal ZstdDecompressionContext(int maxWindowLog)
    {
        decoder = new Decompressor();

        try
        {
            decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, maxWindowLog);
        }
        catch (Exception error)
        {
            decoder.Dispose();
            throw new DecompressionException(error);
        }
    }

    internal bool HasPendingOutput()
    {
        return drain;
    }

    internal bool IsAtFrameBoundary()
    {
        return frameComplete && pendingSegmentBytes == 0 && !readingBlocks;
    }

    internal void Decode(ByteBuf input, ByteBuf output)
    {
        while (output.IsWritable())
        {
            ReadOnlySpan<byte> source = default;
            if (!drain)
            {
                int length = NextSegmentLength(input);
                if (length == 0)
                {
                    return;
                }

                source = FirstReadableSpan(input.AsReadOnlySequence(input.ReaderIndex(), length));
            }

            int writable = output.WritableBytes();
            OperationStatus status = decoder.UnwrapStream(source, output.AsMemory(output.WriterIndex(), writable).Span,
                out int consumed, out int written);
            if (status == OperationStatus.InvalidData || (consumed == 0 && written == 0 && !source.IsEmpty))
            {
                throw new DecompressionException("invalid Zstandard stream or decompression window exceeds the configured limit");
            }

            if (consumed > 0)
            {
                input.SkipBytes(consumed);
                pendingSegmentBytes -= consumed;
            }

            output.WriterIndex(output.WriterIndex() + written);
            frameComplete = status == OperationStatus.Done;

            // A full destination may leave buffered output even after all input was consumed.
            drain = written == writable && !frameComplete;
        }
    }

    private static ReadOnlySpan<byte> FirstReadableSpan(ReadOnlySequence<byte> source)
    {
        foreach (ReadOnlyMemory<byte> segment in source)
        {
            if (!segment.IsEmpty)
            {
                return segment.Span;
            }
        }

        throw new DecompressionException("Missing input for a readable Zstandard frame segment");
    }

    // Submit each frame header separately so the backend applies the streaming window limit.
    private int NextSegmentLength(ByteBuf input)
    {
        int readable = input.ReadableBytes();
        if (pendingSegmentBytes == 0)
        {
            int index = input.ReaderIndex();
            if (readingBlocks)
            {
                if (readable < BLOCK_HEADER_SIZE)
                {
                    return 0;
                }

                int block = input.GetUnsignedMediumLE(index);
                int blockType = (block >> 1) & 3;
                int blockLength = blockType == 1 ? 1 : block >> 3;
                bool last = (block & 1) != 0;
                pendingSegmentBytes = BLOCK_HEADER_SIZE + blockLength + (last && hasChecksum ? 4 : 0);
                readingBlocks = !last;
            }
            else if (!ReadFrameHeader(input, index, readable))
            {
                return 0;
            }
        }

        return (int)Math.Min(readable, pendingSegmentBytes);
    }

    private bool ReadFrameHeader(ByteBuf input, int index, int readable)
    {
        if (readable < 5)
        {
            return false;
        }

        uint magic = unchecked((uint)input.GetIntLE(index));
        if ((magic & 0xFFFFFFF0) == SKIPPABLE_FRAME_MAGIC)
        {
            if (readable < 8)
            {
                return false;
            }

            pendingSegmentBytes = 8L + unchecked((uint)input.GetIntLE(index + 4));
            return true;
        }

        if (magic != FRAME_MAGIC)
        {
            throw new DecompressionException("invalid Zstandard frame magic");
        }

        int descriptor = input.GetByte(index + 4);
        bool singleSegment = (descriptor & 0x20) != 0;
        int sizeFlag = descriptor >> 6;
        int contentSizeLength = sizeFlag == 0 ? (singleSegment ? 1 : 0) : 1 << sizeFlag;
        int dictionaryFlag = descriptor & 3;
        int dictionaryLength = dictionaryFlag == 0 ? 0 : 1 << (dictionaryFlag - 1);

        pendingSegmentBytes = 5 + (singleSegment ? 0 : 1) + contentSizeLength + dictionaryLength;
        hasChecksum = (descriptor & 4) != 0;
        readingBlocks = true;
        return true;
    }

    public void Dispose()
    {
        decoder.Dispose();
    }
}
