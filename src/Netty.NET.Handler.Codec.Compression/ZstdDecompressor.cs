/*
 * Copyright 2025 The Netty Project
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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decompresses Zstandard frames through the incremental decompressor API.</summary>
[UnstableApi]
public sealed class ZstdDecompressor : IDecompressor
{
    /// <summary>Default upper bound on the window log. A value of 27 allows a 128 MiB window.</summary>
    public const int DEFAULT_MAX_WINDOW_LOG = ZstdDecoder.DEFAULT_MAX_WINDOW_LOG;

    private readonly IByteBufAllocator allocator;
    private readonly int outputBufferSize;
    private readonly ZstdDecompressionContext decoder;
    private ByteBuf input;
    private ByteBuf output;
    private bool complete;
    private bool closed;

    internal ZstdDecompressor(Builder builder, IByteBufAllocator allocator)
        : this(builder, allocator, CompressionUtil.DEFAULT_MAX_FORWARD_BYTES)
    {
    }

    // Accept the default as a parameter so fallback sizing can be tested independently.
    internal ZstdDecompressor(Builder builder, IByteBufAllocator allocator, int defaultMaxForwardBytes)
    {
        this.allocator = ObjectUtil.CheckNotNull(allocator, nameof(allocator));
        outputBufferSize = defaultMaxForwardBytes > 0 ? defaultMaxForwardBytes : ZstdDecoder.DEFAULT_OUTPUT_BUFFER_SIZE;
        decoder = new ZstdDecompressionContext(builder.WindowLog);
    }

    public IDecompressor.Status GetStatus()
    {
        if (complete)
        {
            return IDecompressor.Status.COMPLETE;
        }

        if (output != null)
        {
            return IDecompressor.Status.NEED_OUTPUT;
        }

        if (input == null && !decoder.HasPendingOutput())
        {
            return IDecompressor.Status.NEED_INPUT;
        }

        ByteBuf buffer = allocator.Buffer(outputBufferSize, outputBufferSize);
        try
        {
            decoder.Decode(input ?? Unpooled.EmptyBuffer, buffer);

            if (input != null && !input.IsReadable())
            {
                input.Release();
                input = null;
            }

            if (!buffer.IsReadable())
            {
                return IDecompressor.Status.NEED_INPUT;
            }

            output = buffer;
            buffer = null;
            return IDecompressor.Status.NEED_OUTPUT;
        }
        catch (Exception error) when (error is not DecompressionException)
        {
            throw new DecompressionException(error);
        }
        finally
        {
            buffer?.Release();
        }
    }

    public void AddInput(ByteBuf buf)
    {
        if (!buf.IsReadable())
        {
            buf.Release();
            return;
        }

        input = input == null ? buf : ByteToMessageDecoder.MERGE_CUMULATOR.Cumulate(allocator, input, buf);
    }

    public void EndOfInput()
    {
        if (input != null || !decoder.IsAtFrameBoundary())
        {
            throw new DecompressionException("Truncated Zstandard stream");
        }

        complete = true;
    }

    public ByteBuf TakeOutput()
    {
        ByteBuf buffer = output;
        output = null;
        return buffer;
    }

    public void Close()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        try
        {
            input?.Release();
            output?.Release();
        }
        finally
        {
            input = null;
            output = null;
            decoder.Dispose();
        }
    }

    [UnstableApi]
    public static Builder CreateBuilder()
    {
        return new Builder();
    }

    [UnstableApi]
    public sealed class Builder : IDecompressor.AbstractDecompressorBuilder
    {
        internal int WindowLog { get; private set; } = DEFAULT_MAX_WINDOW_LOG;

        internal Builder()
        {
        }

        /// <summary>Sets the maximum window log to bound decompression memory per stream.</summary>
        /// <param name="maxWindowLog">The largest accepted window log, from 10 to 31 inclusive.</param>
        /// <returns>This builder.</returns>
        [UnstableApi]
        public Builder MaxWindowLog(int maxWindowLog)
        {
            WindowLog = ObjectUtil.CheckInRange(maxWindowLog, 10, 31, nameof(maxWindowLog));

            return this;
        }

        public override IDecompressor Build(IByteBufAllocator allocator)
        {
            return new DefensiveDecompressor(new ZstdDecompressor(this, allocator));
        }
    }
}
