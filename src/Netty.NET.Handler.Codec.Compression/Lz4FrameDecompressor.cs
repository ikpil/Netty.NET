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
using System.IO.Hashing;
using K4os.Compression.LZ4;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decompresses lz4-java block streams produced by <see cref="Lz4FrameEncoder"/>.</summary>
[UnstableApi]
public sealed class Lz4FrameDecompressor : InputBufferingDecompressor
{
    private const int DefaultMaxDecompressedLength = 256 * 1024;

    private enum State
    {
        InitBlock,
        DecompressData,
        Finished
    }

    private State _currentState = State.InitBlock;
    private Lz4FrameDecoder.SafeDecompressor _decompressor;
    private ByteBufChecksum _checksum;
    private readonly int _maxDecompressedLength;
    private int _blockType;
    private int _compressedLength;
    private int _decompressedLength;
    private int _currentChecksum;

    internal Lz4FrameDecompressor(Builder builder, IByteBufAllocator allocator) : base(allocator)
    {
        _decompressor = builder.factory() ?? throw new ArgumentException("Factory returned no decompressor", nameof(builder));
        _checksum = builder.checksum == null ? null : ByteBufChecksum.WrapChecksum(builder.checksum);
        _maxDecompressedLength = builder.maxDecompressedLength;
    }

    internal override void ProcessInput(ByteBuf buf)
    {
        if (_currentState != State.InitBlock)
        {
            return;
        }

        if (buf.ReadableBytes() < HeaderLength)
        {
            return;
        }

        long magic = buf.ReadLong();
        if (magic != MagicNumber)
        {
            throw new DecompressionException("unexpected block identifier");
        }

        int token = buf.ReadByte();
        int compressionLevel = (token & 0x0F) + CompressionLevelBase;
        int blockType = token & 0xF0;
        int compressedLength = buf.ReadIntLE();

        if (compressedLength < 0 || compressedLength > MaxBlockSize)
        {
            throw new DecompressionException(
                $"invalid compressedLength: {compressedLength} (expected: 0-{MaxBlockSize})");
        }

        int decompressedLength = buf.ReadIntLE();
        if (decompressedLength > _maxDecompressedLength)
        {
            throw new DecompressionException(
                $"decompressedLength too large: {decompressedLength} (expected: 0-{_maxDecompressedLength})");
        }

        int maxLocalDecompressedLength = 1 << compressionLevel;
        if (decompressedLength < 0 || decompressedLength > maxLocalDecompressedLength)
        {
            throw new DecompressionException(
                $"invalid decompressedLength: {decompressedLength} (expected: 0-{maxLocalDecompressedLength})");
        }

        if (decompressedLength == 0 && compressedLength != 0 ||
            decompressedLength != 0 && compressedLength == 0 ||
            blockType == BlockTypeNonCompressed && decompressedLength != compressedLength)
        {
            throw new DecompressionException(
                $"stream corrupted: compressedLength({compressedLength}) and decompressedLength({decompressedLength}) mismatch");
        }

        int currentChecksum = buf.ReadIntLE();
        if (decompressedLength == 0 && compressedLength == 0)
        {
            if (currentChecksum != 0)
            {
                throw new DecompressionException("stream corrupted: checksum error");
            }

            _currentState = State.Finished;
            _decompressor = null;
            _checksum = null;
            return;
        }

        _blockType = blockType;
        _compressedLength = compressedLength;
        _decompressedLength = decompressedLength;
        _currentChecksum = currentChecksum;
        _currentState = State.DecompressData;
    }

    public override IDecompressor.Status GetStatus()
    {
        switch (_currentState)
        {
            case State.InitBlock:
                return IDecompressor.Status.NEED_INPUT;

            case State.DecompressData:
                return Available() < _compressedLength ? IDecompressor.Status.NEED_INPUT : IDecompressor.Status.NEED_OUTPUT;

            case State.Finished:
                return IDecompressor.Status.COMPLETE;

            default:
                throw new InvalidOperationException("Unexpected state: " + _currentState);
        }
    }

    public override void EndOfInput()
    {
        throw new DecompressionException("Unexpected end of input");
    }

    internal override ByteBuf ProcessOutput(ByteBuf @in)
    {
        ByteBuf uncompressed = null;

        try
        {
            switch (_blockType)
            {
                case BlockTypeNonCompressed:
                    // Advance the reader index only after processing the block.
                    uncompressed = @in.RetainedSlice(@in.ReaderIndex(), _decompressedLength);
                    break;

                case BlockTypeCompressed:
                    uncompressed = allocator.Buffer(_decompressedLength, _decompressedLength);
                    ReadOnlySpan<byte> inBuffer = CompressionUtil.SafeNioBuffer(
                        @in, @in.ReaderIndex(), _compressedLength).Span;
                    Span<byte> outBuffer = uncompressed.AsSpan(uncompressed.WriterIndex(), _decompressedLength);

                    if (inBuffer.Length < _compressedLength || outBuffer.Length < _decompressedLength)
                    {
                        throw new DecompressionException(
                            $"buffer lengths too small: compressed({inBuffer.Length}/{_compressedLength}), " +
                            $"decompressed({outBuffer.Length}/{_decompressedLength})");
                    }

                    int actualDecompressedLength = _decompressor(inBuffer, outBuffer);

                    if (actualDecompressedLength != _decompressedLength)
                    {
                        throw new DecompressionException(
                            $"stream corrupted: decompressedLength({_decompressedLength}) and " +
                            $"actual length({actualDecompressedLength}) mismatch");
                    }

                    uncompressed.WriterIndex(uncompressed.WriterIndex() + actualDecompressedLength);
                    break;

                default:
                    throw new DecompressionException(
                        $"unexpected blockType: {_blockType} (expected: {BlockTypeNonCompressed} or {BlockTypeCompressed})");
            }

            @in.SkipBytes(_compressedLength);

            if (_checksum != null)
            {
                CompressionUtil.CheckChecksum(_checksum, uncompressed, _currentChecksum);
            }

            _currentState = State.InitBlock;
            return uncompressed;
        }
        catch (Exception)
        {
            uncompressed?.Release();
            throw;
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
        internal Func<Lz4FrameDecoder.SafeDecompressor> factory = static () => LZ4Codec.Decode;
        internal NonCryptographicHashAlgorithm checksum;
        internal int maxDecompressedLength = DefaultMaxDecompressedLength;

        internal Builder()
        {
        }

        /// <summary>Sets the factory for the LZ4 block decompressor.</summary>
        public Builder Factory(Func<Lz4FrameDecoder.SafeDecompressor> factory)
        {
            ArgumentNullException.ThrowIfNull(factory);
            this.factory = factory;
            return this;
        }

        /// <summary>Sets the checksum used to validate blocks. Validation is disabled by default.</summary>
        public Builder Checksum(NonCryptographicHashAlgorithm checksum)
        {
            this.checksum = checksum;
            return this;
        }

        /// <summary>Enables validation using the default xxHash checksum.</summary>
        public Builder DefaultChecksum()
        {
            return Checksum(new Lz4XXHash32(DefaultSeed));
        }

        /// <summary>Limits decompressed blocks to 256 KiB by default. Zero allows the format maximum of 32 MiB.</summary>
        public Builder MaxDecompressedLength(int maxDecompressedLength)
        {
            this.maxDecompressedLength = maxDecompressedLength == 0 ? MaxBlockSize :
                ObjectUtil.CheckInRange(maxDecompressedLength, 0, MaxBlockSize, nameof(maxDecompressedLength));
            return this;
        }

        public override IDecompressor Build(IByteBufAllocator allocator)
        {
            return new DefensiveDecompressor(new Lz4FrameDecompressor(this, allocator));
        }
    }
}
