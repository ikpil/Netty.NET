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
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decompresses Zstandard frames across inbound buffers.</summary>
public sealed class ZstdDecoder : ByteToMessageDecoder
{
    public const int DEFAULT_MAXIMUM_ALLOCATION_SIZE = 4 * 1024 * 1024;
    public const int DEFAULT_MAX_WINDOW_LOG = 27;
    internal const int DEFAULT_OUTPUT_BUFFER_SIZE = 64 * 1024;

    private readonly int outputBufferSize;
    private readonly int maxWindowLog;
    private ZstdDecompressionContext decoder;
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
        decoder = new ZstdDecompressionContext(maxWindowLog);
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
            while (input.IsReadable() || decoder.HasPendingOutput())
            {
                decoded = ctx.Alloc().HeapBuffer(capacity, capacity);
                decoder.Decode(input, decoded);
                bool filled = !decoded.IsWritable();

                if (decoded.IsReadable())
                {
                    ByteBuf message = decoded;
                    decoded = null;
                    needsRead = false;
                    ctx.FireChannelRead(message);
                }

                if (!filled)
                {
                    break;
                }

                capacity = (int)Math.Min(outputBufferSize, 2L * capacity);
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
