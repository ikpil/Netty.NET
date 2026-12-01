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
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decompresses Zstandard frames across inbound buffers.</summary>
public sealed class ZstdDecoder : ByteToMessageDecoder
{
    public const int DEFAULT_MAXIMUM_ALLOCATION_SIZE = 4 * 1024 * 1024;
    public const int DEFAULT_MAX_WINDOW_LOG = 27;
    internal const int DEFAULT_OUTPUT_BUFFER_SIZE = 64 * 1024;
    private const uint FRAME_MAGIC = 0xFD2FB528;
    private const uint SKIPPABLE_FRAME_MAGIC = 0x184D2A50;
    private const int BLOCK_HEADER_SIZE = 3;

    private readonly int outputBufferSize;
    private readonly int maxWindowLog;
    private Decompressor decoder;
    private long pendingSegmentBytes;
    private bool readingBlocks;
    private bool hasChecksum;
    private bool needsRead;
    private bool corrupted;

    public ZstdDecoder() : this(DEFAULT_MAXIMUM_ALLOCATION_SIZE)
    {
    }

    public ZstdDecoder(int maximumAllocationSize) : this(maximumAllocationSize, DEFAULT_MAX_WINDOW_LOG)
    {
    }

    public ZstdDecoder(int maximumAllocationSize, int maxWindowLog)
        : this(maximumAllocationSize, maxWindowLog, CompressionUtil.DEFAULT_MAX_FORWARD_BYTES)
    {
    }

    internal ZstdDecoder(int maximumAllocationSize, int maxWindowLog, int defaultMaxForwardBytes)
    {
        ObjectUtil.CheckPositiveOrZero(maximumAllocationSize, nameof(maximumAllocationSize));
        int maxForwardBytes = maximumAllocationSize > 0 ? maximumAllocationSize : defaultMaxForwardBytes;
        outputBufferSize = maxForwardBytes > 0 ? maxForwardBytes : DEFAULT_OUTPUT_BUFFER_SIZE;
        this.maxWindowLog = ObjectUtil.CheckInRange(maxWindowLog, 10, 31, nameof(maxWindowLog));
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        base.HandlerAdded(ctx);
        decoder = new Decompressor();

        try
        {
            decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, maxWindowLog);
        }
        catch
        {
            decoder.Dispose();
            decoder = null;
            throw;
        }
    }

    protected override void HandlerRemoved0(IChannelHandlerContext ctx)
    {
        try
        {
            decoder?.Dispose();
            decoder = null;
        }
        finally
        {
            base.HandlerRemoved0(ctx);
        }
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf input, IList<object> output)
    {
        needsRead = true;
        if (corrupted)
        {
            input.SkipBytes(input.ReadableBytes());
            return;
        }

        // Start small for partial input and grow only after the decoder produces output.
        int capacity = (int)Math.Min(outputBufferSize, Math.Max(256, 2L * input.ReadableBytes()));
        ByteBuf decoded = null;
        try
        {
            while (input.IsReadable())
            {
                int length = NextSegmentLength(input);
                if (length == 0)
                {
                    break;
                }

                foreach (ReadOnlyMemory<byte> segment in input.AsReadOnlySequence(input.ReaderIndex(), length))
                {
                    DecodeSegment(ctx, input, segment.Span, ref decoded, ref capacity);
                }
            }

            if (decoded != null && decoded.IsReadable())
            {
                ForwardOutput(ctx, ref decoded);
            }
        }
        catch (DecompressionException)
        {
            corrupted = true;
            throw;
        }
        catch (Exception error)
        {
            corrupted = true;
            throw new DecompressionException(error);
        }
        finally
        {
            decoded?.Release();
        }
    }

    private void DecodeSegment(IChannelHandlerContext ctx, ByteBuf input, ReadOnlySpan<byte> remaining,
        ref ByteBuf decoded, ref int capacity)
    {
        bool drain = false;
        while (!remaining.IsEmpty || drain)
        {
            decoded ??= ctx.Alloc().HeapBuffer(capacity, capacity);
            int writable = decoded.WritableBytes();
            OperationStatus status = decoder.UnwrapStream(remaining,
                decoded.AsMemory(decoded.WriterIndex(), writable).Span, out int consumed, out int written);
            if (status == OperationStatus.InvalidData || (consumed == 0 && written == 0 && !remaining.IsEmpty))
            {
                throw new DecompressionException("invalid Zstandard stream or decompression window exceeds the configured limit");
            }

            input.SkipBytes(consumed);
            remaining = remaining[consumed..];
            decoded.WriterIndex(decoded.WriterIndex() + written);

            // A full destination may leave buffered output even after all input was consumed.
            drain = written == writable && status != OperationStatus.Done;
            if (!decoded.IsWritable())
            {
                ForwardOutput(ctx, ref decoded);
                capacity = (int)Math.Min(outputBufferSize, 2L * capacity);
            }
        }
    }

    // Give the backend each frame header separately so its complete-frame shortcut
    // cannot bypass the window limit. Track encoded block lengths until the next header.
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

        int length = (int)Math.Min(readable, pendingSegmentBytes);
        pendingSegmentBytes -= length;
        return length;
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

    private void ForwardOutput(IChannelHandlerContext ctx, ref ByteBuf decoded)
    {
        ByteBuf message = decoded;
        decoded = null;
        needsRead = false;
        ctx.FireChannelRead(message);
    }

    public override void ChannelReadComplete(IChannelHandlerContext ctx)
    {
        DiscardSomeReadBytes();

        if (needsRead && !ctx.Channel().Config().IsAutoRead())
        {
            ctx.Read();
        }

        ctx.FireChannelReadComplete();
    }
}
