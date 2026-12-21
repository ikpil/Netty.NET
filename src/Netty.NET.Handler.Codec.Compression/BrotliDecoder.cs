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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using SystemBrotliDecoder = System.IO.Compression.BrotliDecoder;

namespace Netty.NET.Handler.Codec.Compression;

/**
 * Decompresses a {@link ByteBuf} encoded with the brotli format.
 * <p>
 * See <a href="https://github.com/google/brotli">brotli</a>.
 */
// Drain it before reporting completion and reject trailing bytes in the pushed input.
public sealed class BrotliDecoder : ByteToMessageDecoder
{

    private static readonly int DEFAULT_MAX_FORWARD_BYTES = CompressionUtil.DEFAULT_MAX_FORWARD_BYTES;
    private const int DEFAULT_INPUT_BUFFER_SIZE = 8 * 1024;

    // Limit each pull to 64 KiB so one decode step cannot forward an unbounded output chunk.
    internal const int DEFAULT_OUTPUT_BUFFER_SIZE = 64 * 1024;

    private enum State
    {
        DONE, NEEDS_MORE_INPUT, ERROR
    }

    static BrotliDecoder()
    {
        Brotli.EnsureAvailability();
    }

    private readonly int inputBufferSize;
    private readonly int outputBufferSize;
    private readonly int maxForwardBytes;
    private SystemBrotliDecoder decoder;
    private bool destroyed;
    private bool needsRead;
    private ByteBuf accumBuffer;
    private byte[] inputBuffer;
    private int inputOffset;
    private int inputLength;
    private byte[] outputBuffer;
    private int outputLength;
    private OperationStatus lastStatus = OperationStatus.NeedMoreData;

    /**
     * Creates a new BrotliDecoder with a default 8kB input buffer
     */
    public BrotliDecoder() : this(DEFAULT_INPUT_BUFFER_SIZE)
    {
    }

    /**
     * Creates a new BrotliDecoder
     * @param inputBufferSize desired size of the input buffer in bytes
     */
    public BrotliDecoder(int inputBufferSize)
            : this(inputBufferSize == 0 ? DEFAULT_INPUT_BUFFER_SIZE : inputBufferSize, 0, DEFAULT_MAX_FORWARD_BYTES)
    {
    }

    /**
     * Creates a new BrotliDecoder
     * @param inputBufferSize desired size of the input buffer in bytes
     * @param outputBufferSize desired max size of the output buffer in bytes
     *                         (produce multiple output buffers if exceeded)
     */
    public BrotliDecoder(int inputBufferSize, int outputBufferSize)
        : this(inputBufferSize, ObjectUtil.CheckPositive(outputBufferSize, nameof(outputBufferSize)), DEFAULT_MAX_FORWARD_BYTES)
    {
    }

    internal BrotliDecoder(int inputBufferSize, int outputBufferSize, int defaultMaxForwardBytes)
    {
        this.inputBufferSize = ObjectUtil.CheckPositive(inputBufferSize, nameof(inputBufferSize));
        maxForwardBytes = outputBufferSize > 0 ? outputBufferSize : defaultMaxForwardBytes;
        this.outputBufferSize = maxForwardBytes > 0 ? maxForwardBytes : DEFAULT_OUTPUT_BUFFER_SIZE;
    }

    /**
     * Creates a new {@link BrotliDecoder} that use the {@code maxAllocation}
     * semantics: the supplied value bounds the size of the emitted decompressed chunks.
     * The input buffer size stays at the decoder's default.
     *
     * @param maxAllocation maximum size, in bytes, of each decompressed output
     *                      buffer forwarded downstream; if {@code 0}, the
     *                      decoder's default output cap is used.
     */
    public static BrotliDecoder NewDecoderWithMaxAllocation(int maxAllocation)
    {
        ObjectUtil.CheckPositiveOrZero(maxAllocation, "maxAllocation");

        return maxAllocation > 0 ?
                new BrotliDecoder(DEFAULT_INPUT_BUFFER_SIZE, maxAllocation) :
                new BrotliDecoder();
    }

    private void ForwardOutput(IChannelHandlerContext ctx)
    {
        ReadOnlySpan<byte> nativeBuffer = outputBuffer.AsSpan(0, outputLength);
        // nativeBuffer actually wraps brotli's internal buffer so we need to copy its content
        int remaining = nativeBuffer.Length;

        if (accumBuffer == null)
        {
            accumBuffer = ctx.Alloc().Buffer(remaining);
        }

        accumBuffer.WriteBytes(nativeBuffer);
        Pull();
        needsRead = false;

        if (accumBuffer.IsReadable() && accumBuffer.ReadableBytes() >= maxForwardBytes)
        {
            ctx.FireChannelRead(accumBuffer);
            accumBuffer = null;
        }
    }

    private void FlushAccumBuffer(IChannelHandlerContext ctx)
    {
        if (accumBuffer != null && accumBuffer.IsReadable())
        {
            ctx.FireChannelRead(accumBuffer);
        }
        else if (accumBuffer != null)
        {
            accumBuffer.Release();
        }

        accumBuffer = null;
    }

    private State Decompress(IChannelHandlerContext ctx, ByteBuf input)
    {
        for (;;)
        {
            switch (lastStatus)
            {
                case OperationStatus.Done:
                    if (outputLength != 0)
                    {
                        ForwardOutput(ctx);
                        break;
                    }

                    return inputOffset == inputLength ? State.DONE : State.ERROR;

                case OperationStatus.NeedMoreData:
                    while (outputLength != 0)
                    {
                        ForwardOutput(ctx);
                    }

                    if (!input.IsReadable())
                    {
                        return State.NEEDS_MORE_INPUT;
                    }

                    byte[] decoderInputBuffer = inputBuffer;
                    int readBytes = ReadBytes(input, decoderInputBuffer);
                    Push(readBytes);
                    break;

                case OperationStatus.DestinationTooSmall:
                    ForwardOutput(ctx);
                    break;

                default:
                    return State.ERROR;
            }
        }
    }

    private static int ReadBytes(ByteBuf @in, byte[] dest)
    {
        int limit = Math.Min(@in.ReadableBytes(), dest.Length);
        @in.ReadBytes(dest.AsSpan(0, limit));
        return limit;
    }

    private void Push(int length)
    {
        if (length != 0)
        {
            inputOffset = 0;
            inputLength = length;
        }

        // The CLR decoder can produce a partial result on each input push.
        int buffered = accumBuffer?.ReadableBytes() ?? 0;
        int capacity = buffered < maxForwardBytes
            ? Math.Min(outputBuffer.Length, maxForwardBytes - buffered)
            : outputBuffer.Length;
        lastStatus = decoder.Decompress(inputBuffer.AsSpan(inputOffset, inputLength - inputOffset), outputBuffer.AsSpan(0, capacity),
                out int bytesConsumed, out outputLength);
        inputOffset += bytesConsumed;

        if (lastStatus == OperationStatus.NeedMoreData && outputLength == capacity)
        {
            lastStatus = OperationStatus.DestinationTooSmall;
        }
    }

    private void Pull()
    {
        outputLength = 0;

        if (lastStatus == OperationStatus.DestinationTooSmall)
        {
            Push(0);
        }
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        decoder = new SystemBrotliDecoder();
        inputBuffer = new byte[inputBufferSize];
        outputBuffer = new byte[Math.Min(outputBufferSize, DEFAULT_OUTPUT_BUFFER_SIZE)];
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf @in, IList<object> @out)
    {
        needsRead = true;

        if (destroyed)
        {
            // Skip data received after finished.
            @in.SkipBytes(@in.ReadableBytes());
            return;
        }

        if (!@in.IsReadable())
        {
            return;
        }

        try
        {
            State state = Decompress(ctx, @in);
            if (state == State.DONE)
            {
                Destroy();
            }
            else if (state == State.ERROR)
            {
                throw new DecompressionException("Brotli stream corrupted");
            }
        }
        catch (Exception)
        {
            Destroy();
            throw;
        }
        finally
        {
            FlushAccumBuffer(ctx);
        }
    }

    private void Destroy()
    {
        if (!destroyed)
        {
            destroyed = true;
            decoder.Dispose();
        }
    }

    protected override void HandlerRemoved0(IChannelHandlerContext ctx)
    {
        try
        {
            Destroy();
        }
        finally
        {
            base.HandlerRemoved0(ctx);
        }
    }

    public override void ChannelInactive(IChannelHandlerContext ctx)
    {
        try
        {
            Destroy();
        }
        finally
        {
            base.ChannelInactive(ctx);
        }
    }

    public override void ChannelReadComplete(IChannelHandlerContext ctx)
    {
        // Discard bytes of the cumulation buffer if needed.
        DiscardSomeReadBytes();

        if (needsRead && !ctx.Channel().Config().IsAutoRead())
        {
            ctx.Read();
        }

        ctx.FireChannelReadComplete();
    }
}
