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
using System.IO.Hashing;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using K4os.Compression.LZ4;
using Netty.NET.Buffer;
using Netty.NET.Common.Concurrent;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Compresses outgoing buffers in the block format used by lz4-java's LZ4BlockOutputStream.</summary>
public class Lz4FrameEncoder : MessageToByteEncoder<ByteBuf>
{
    public delegate int Compressor(ReadOnlySpan<byte> source, Span<byte> destination);

    internal const int DefaultMaxEncodeSize = int.MaxValue;

    private readonly int _blockSize;
    private readonly Compressor _compressor;
    private readonly ByteBufChecksum _checksum;
    private readonly int _compressionLevel;
    private ByteBuf _buffer;
    private readonly int _maxEncodeSize;
    private volatile bool _finished;
    private volatile IChannelHandlerContext _ctx;

    public Lz4FrameEncoder() : this(false)
    {
    }

    public Lz4FrameEncoder(bool highCompressor)
        : this(DefaultFactory, highCompressor, DefaultBlockSize, new Lz4XXHash32(DefaultSeed))
    {
    }

    public Lz4FrameEncoder(Func<bool, Compressor> factory, bool highCompressor, int blockSize,
        NonCryptographicHashAlgorithm checksum)
        : this(factory, highCompressor, blockSize, checksum, DefaultMaxEncodeSize)
    {
    }

    /// <param name="factory">Selects the fast or high-compression LZ4 compressor.</param>
    /// <param name="highCompressor">Use high compression at the expense of speed.</param>
    /// <param name="blockSize">Bytes buffered per block, from 64 bytes through 32 MiB.</param>
    /// <param name="checksum">Computes the checksum of each uncompressed block.</param>
    /// <param name="maxEncodeSize">Maximum allocation for a single encode operation.</param>
    public Lz4FrameEncoder(Func<bool, Compressor> factory, bool highCompressor, int blockSize,
        NonCryptographicHashAlgorithm checksum, int maxEncodeSize)
        : base(typeof(ByteBuf))
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(checksum);

        _compressor = factory(highCompressor) ?? throw new ArgumentException("Factory returned no compressor", nameof(factory));
        _checksum = ByteBufChecksum.WrapChecksum(checksum);
        _compressionLevel = CompressionLevel(blockSize);
        _blockSize = blockSize;
        _maxEncodeSize = ObjectUtil.CheckPositive(maxEncodeSize, nameof(maxEncodeSize));
    }

    internal static Compressor DefaultFactory(bool highCompressor)
    {
        LZ4Level level = highCompressor ? LZ4Level.L09_HC : LZ4Level.L00_FAST;
        return (source, destination) => LZ4Codec.Encode(source, destination, level);
    }

    private static int CompressionLevel(int blockSize)
    {
        if (blockSize < MinBlockSize || blockSize > MaxBlockSize)
        {
            throw new ArgumentException($"blockSize: {blockSize} (expected: {MinBlockSize}-{MaxBlockSize})");
        }

        int compressionLevel = 32 - BitOperations.LeadingZeroCount((uint)(blockSize - 1));
        return Math.Max(0, compressionLevel - CompressionLevelBase);
    }

    protected override ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf msg, bool preferDirect)
    {
        return AllocateBuffer(ctx, msg, preferDirect, true);
    }

    private ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf msg, bool preferDirect, bool allowEmptyReturn)
    {
        int targetBufSize = 0;
        int remaining = unchecked(msg.ReadableBytes() + _buffer.ReadableBytes());

        if (remaining < 0)
        {
            throw new EncoderException("too much data to allocate a buffer for compression");
        }

        while (remaining > 0)
        {
            int curSize = Math.Min(_blockSize, remaining);
            remaining -= curSize;
            targetBufSize = unchecked(targetBufSize + LZ4Codec.MaximumOutputSize(curSize) + HeaderLength);
        }

        // The per-block overhead can overflow the total even when the input size fits.
        if (targetBufSize > _maxEncodeSize || targetBufSize < 0)
        {
            throw new EncoderException($"requested encode buffer size ({targetBufSize} bytes) exceeds the maximum " +
                                       $"allowable size ({_maxEncodeSize} bytes)");
        }

        if (allowEmptyReturn && targetBufSize < _blockSize)
        {
            return Unpooled.EmptyBuffer;
        }

        if (preferDirect)
        {
            return ctx.Alloc().IoBuffer(targetBufSize, targetBufSize);
        }

        return ctx.Alloc().HeapBuffer(targetBufSize, targetBufSize);
    }

    protected override void Encode(IChannelHandlerContext ctx, ByteBuf @in, ByteBuf @out)
    {
        if (_finished)
        {
            if (!@out.IsWritable(@in.ReadableBytes()))
            {
                throw new InvalidOperationException("encode finished and not enough space to write remaining data");
            }

            @out.WriteBytes(@in);
            return;
        }

        ByteBuf buffer = _buffer;
        int length;

        while ((length = @in.ReadableBytes()) > 0)
        {
            int nextChunkSize = Math.Min(length, buffer.WritableBytes());
            @in.ReadBytes(buffer, nextChunkSize);

            if (!buffer.IsWritable())
            {
                FlushBufferedData(@out);
            }
        }
    }

    private void FlushBufferedData(ByteBuf @out)
    {
        int flushableBytes = _buffer.ReadableBytes();
        if (flushableBytes == 0)
        {
            return;
        }

        _checksum.Reset();
        _checksum.Update(_buffer, _buffer.ReaderIndex(), flushableBytes);
        int check = (int)_checksum.GetValue();

        int bufSize = LZ4Codec.MaximumOutputSize(flushableBytes) + HeaderLength;
        @out.EnsureWritable(bufSize);
        int idx = @out.WriterIndex();
        Span<byte> destination = @out.AsSpan(idx + HeaderLength, @out.WritableBytes() - HeaderLength);
        int compressedLength = _compressor(_buffer.AsSpan(_buffer.ReaderIndex(), flushableBytes), destination);

        if (compressedLength <= 0)
        {
            throw new CompressionException("LZ4 block compression failed");
        }

        int blockType;
        if (compressedLength >= flushableBytes)
        {
            blockType = BlockTypeNonCompressed;
            compressedLength = flushableBytes;
            @out.SetBytes(idx + HeaderLength, _buffer, _buffer.ReaderIndex(), flushableBytes);
        }
        else
        {
            blockType = BlockTypeCompressed;
        }

        @out.SetLong(idx, MagicNumber);
        @out.SetByte(idx + TokenOffset, blockType | _compressionLevel);
        @out.SetIntLE(idx + CompressedLengthOffset, compressedLength);
        @out.SetIntLE(idx + DecompressedLengthOffset, flushableBytes);
        @out.SetIntLE(idx + ChecksumOffset, check);
        @out.WriterIndex(idx + HeaderLength + compressedLength);
        _buffer.Clear();
    }

    public override void Flush(IChannelHandlerContext ctx)
    {
        if (_buffer != null && _buffer.IsReadable())
        {
            ByteBuf buf = AllocateBuffer(ctx, Unpooled.EmptyBuffer, IsPreferDirect(), false);
            FlushBufferedData(buf);
            _ = ctx.WriteAsync(buf);
        }

        ctx.Flush();
    }

    private Task FinishEncode(IChannelHandlerContext ctx, CancellationToken cancellationToken)
    {
        if (_finished)
        {
            return Task.CompletedTask;
        }

        _finished = true;
        ByteBuf footer = ctx.Alloc().HeapBuffer(LZ4Codec.MaximumOutputSize(_buffer.ReadableBytes()) + HeaderLength);
        FlushBufferedData(footer);
        footer.EnsureWritable(HeaderLength);

        int idx = footer.WriterIndex();
        footer.SetLong(idx, MagicNumber);
        footer.SetByte(idx + TokenOffset, BlockTypeNonCompressed | _compressionLevel);
        footer.SetInt(idx + CompressedLengthOffset, 0);
        footer.SetInt(idx + DecompressedLengthOffset, 0);
        footer.SetInt(idx + ChecksumOffset, 0);
        footer.WriterIndex(idx + HeaderLength);
        return ctx.WriteAndFlushAsync(footer, cancellationToken);
    }

    public bool IsClosed()
    {
        return _finished;
    }

    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        IChannelHandlerContext ctx = Ctx();
        IEventExecutor executor = ctx.Executor();

        if (executor.InEventLoop())
        {
            return FinishEncode(ctx, cancellationToken);
        }

        TaskCompletionSource promise = new TaskCompletionSource();
        executor.Execute(() =>
        {
            Task f = FinishEncode(Ctx(), cancellationToken);
            _ = f.ContinueWith(static (t, state) => ((TaskCompletionSource)state).TrySetFromTask(t), promise,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        });

        return promise.Task;
    }

    public override Task CloseAsync(IChannelHandlerContext ctx, CancellationToken cancellationToken)
    {
        Task f = FinishEncode(ctx, CancellationToken.None);
        return EncoderUtil.CloseAfterFinishEncode(ctx, f, cancellationToken);
    }

    private IChannelHandlerContext Ctx()
    {
        return _ctx ?? throw new InvalidOperationException("not added to a pipeline");
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        _ctx = ctx;
        _buffer = Unpooled.WrappedBuffer(new byte[_blockSize]);
        _buffer.Clear();
    }

    public override void HandlerRemoved(IChannelHandlerContext ctx)
    {
        base.HandlerRemoved(ctx);

        if (_buffer != null)
        {
            _buffer.Release();
            _buffer = null;
        }
    }

    internal ByteBuf GetBackingBuffer()
    {
        return _buffer;
    }
}
