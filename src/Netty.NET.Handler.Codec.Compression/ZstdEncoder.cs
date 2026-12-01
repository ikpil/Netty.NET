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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using ZstdSharp;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Compresses each block of a byte buffer into an independent Zstandard frame.</summary>
public sealed class ZstdEncoder : MessageToByteEncoder<ByteBuf>
{
    private readonly ZstdOptions options;
    private Compressor compressor;

    public ZstdEncoder() : this(ZstdOptions.DEFAULT)
    {
    }

    public ZstdEncoder(int compressionLevel)
        : this(compressionLevel, ZstdOptions.DEFAULT_BLOCK_SIZE, ZstdOptions.DEFAULT_MAX_ENCODE_SIZE)
    {
    }

    public ZstdEncoder(int blockSize, int maxEncodeSize)
        : this(Compressor.DefaultCompressionLevel, blockSize, maxEncodeSize)
    {
    }

    public ZstdEncoder(int compressionLevel, int blockSize, int maxEncodeSize)
        : this(new ZstdOptions(compressionLevel, blockSize, maxEncodeSize))
    {
    }

    internal ZstdEncoder(ZstdOptions options)
    {
        this.options = options;
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        compressor = new Compressor(options.CompressionLevel());
    }

    public override void HandlerRemoved(IChannelHandlerContext ctx)
    {
        compressor?.Dispose();
        compressor = null;

        base.HandlerRemoved(ctx);
    }

    protected override ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf message, bool preferDirect)
    {
        int length = Math.Min(message.ReadableBytes(), options.BlockSize());
        ulong bound = Compressor.GetCompressBoundLong((ulong)length);

        // Encode rejects oversized blocks after MessageToByteEncoder has taken ownership of the input.
        int capacity = length > 0 && bound <= (ulong)options.MaxEncodeSize() ? (int)bound : 0;
        return ctx.Alloc().DirectBuffer(capacity);
    }

    protected override void Encode(IChannelHandlerContext ctx, ByteBuf input, ByteBuf output)
    {
        while (input.IsReadable())
        {
            int length = Math.Min(input.ReadableBytes(), options.BlockSize());
            ulong bound = Compressor.GetCompressBoundLong((ulong)length);
            if (bound > (ulong)options.MaxEncodeSize())
            {
                throw new EncoderException($"requested encode buffer size ({bound} bytes) exceeds " +
                    $"the maximum allowable size ({options.MaxEncodeSize()} bytes)");
            }

            int writerIndex = output.WriterIndex();
            output.EnsureWritable((int)bound);
            ReadOnlySpan<byte> source = CompressionUtil.SafeNioBuffer(input, input.ReaderIndex(), length).Span;

            int written;
            try
            {
                written = compressor.Wrap(source, output.AsMemory(writerIndex, (int)bound).Span);
            }
            catch (ZstdException error)
            {
                throw new CompressionException(error);
            }

            output.WriterIndex(writerIndex + written);
            input.SkipBytes(length);
        }
    }
}
