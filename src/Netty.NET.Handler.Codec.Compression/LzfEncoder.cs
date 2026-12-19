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

using System;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Compresses outgoing buffers using the chunked LZF format.</summary>
public class LzfEncoder : MessageToByteEncoder<ByteBuf>
{
    private const int MinBlockToCompress = 16;
    private readonly int _compressThreshold;
    private readonly ChunkEncoder _encoder;

    public LzfEncoder() : this(MaxChunkLen)
    {
    }

    [Obsolete("Use the constructor without safeInstance. The managed encoder always uses bounded spans.")]
    public LzfEncoder(bool safeInstance) : this()
    {
    }

    [Obsolete("Use the constructor without safeInstance. The managed encoder always uses bounded spans.")]
    public LzfEncoder(bool safeInstance, int totalLength) : this(totalLength)
    {
    }

    [Obsolete("Use the constructor without safeInstance. The managed encoder always uses bounded spans.")]
    public LzfEncoder(bool safeInstance, int totalLength, int compressThreshold) : this(totalLength, compressThreshold)
    {
    }

    public LzfEncoder(int totalLength) : this(totalLength, MinBlockToCompress)
    {
    }

    public LzfEncoder(int totalLength, int compressThreshold) : base(typeof(ByteBuf), false)
    {
        if (totalLength < MinBlockToCompress || totalLength > MaxChunkLen)
        {
            throw new ArgumentException($"totalLength: {totalLength} (expected: {MinBlockToCompress}-{MaxChunkLen})");
        }

        if (compressThreshold < MinBlockToCompress)
        {
            throw new ArgumentException($"compressThreshold:{compressThreshold} expected >={MinBlockToCompress}");
        }

        _compressThreshold = compressThreshold;
        _encoder = new ChunkEncoder();
    }

    protected override void Encode(IChannelHandlerContext ctx, ByteBuf @in, ByteBuf @out)
    {
        int length = @in.ReadableBytes();
        ReadOnlySpan<byte> input = CompressionUtil.SafeNioBuffer(@in, @in.ReaderIndex(), length).Span;

        // The workspace estimate may under-count by one.
        int maxOutputLength = checked(EstimateMaxWorkspaceSize(length) + 1);
        @out.EnsureWritable(maxOutputLength);
        Span<byte> output = @out.AsSpan(@out.WriterIndex(), maxOutputLength);
        int outputLength;

        if (length >= _compressThreshold)
        {
            outputLength = EncodeCompress(input, output);
        }
        else
        {
            outputLength = EncodeNonCompress(input, output);
        }

        @out.WriterIndex(@out.WriterIndex() + outputLength);
        @in.SkipBytes(length);
    }

    private int EncodeCompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int inputPtr = 0;
        int outputPtr = 0;

        do
        {
            int chunkLen = Math.Min(MaxChunkLen, input.Length - inputPtr);
            outputPtr += _encoder.AppendEncodedChunk(input.Slice(inputPtr, chunkLen), inputPtr, output[outputPtr..]);
            inputPtr += chunkLen;
        }
        while (inputPtr < input.Length);

        return outputPtr;
    }

    private static int EncodeNonCompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int outputPtr = 0;

        do
        {
            int chunkLen = Math.Min(MaxChunkLen, input.Length);
            outputPtr += AppendNonCompressed(input[..chunkLen], output[outputPtr..]);
            input = input[chunkLen..];
        }
        while (!input.IsEmpty);

        return outputPtr;
    }

    public override void HandlerRemoved(IChannelHandlerContext ctx)
    {
        _encoder.Dispose();
        base.HandlerRemoved(ctx);
    }
}
