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
using System.Collections.Generic;
using System.IO.Hashing;
using K4os.Compression.LZ4;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.Lz4Constants;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decodes the block stream format used by lz4-java's LZ4BlockOutputStream.</summary>
/// <remarks>
/// Raw LZ4 blocks omit both lengths. Each block here is preceded by the magic number,
/// token, compressed length, decompressed length and checksum.
/// </remarks>
public class Lz4FrameDecoder : ByteToMessageDecoder
{
    public delegate int SafeDecompressor(ReadOnlySpan<byte> source, Span<byte> destination);

    private enum State
    {
        InitBlock,
        DecompressData,
        Finished,
        Corrupted
    }

    private readonly int _maxDecompressedLength;
    private State _currentState = State.InitBlock;
    private SafeDecompressor _decompressor;
    private ByteBufChecksum _checksum;
    private int _blockType;
    private int _compressedLength;
    private int _decompressedLength;
    private int _currentChecksum;

    /// <summary>Creates a decoder with checksum validation disabled for performance.</summary>
    public Lz4FrameDecoder() : this(false)
    {
    }

    public Lz4FrameDecoder(bool validateChecksums)
        : this(DefaultFactory, validateChecksums)
    {
    }

    /// <param name="validateChecksums">Validate each checksum against the uncompressed data.</param>
    /// <param name="maxDecompressedLength">Maximum uncompressed bytes per block, or zero for the format limit.</param>
    public Lz4FrameDecoder(bool validateChecksums, int maxDecompressedLength)
        : this(DefaultFactory, validateChecksums ? new Lz4XXHash32(DefaultSeed) : null, maxDecompressedLength)
    {
    }

    public Lz4FrameDecoder(Func<SafeDecompressor> factory, bool validateChecksums)
        : this(factory, validateChecksums ? new Lz4XXHash32(DefaultSeed) : null)
    {
    }

    public Lz4FrameDecoder(Func<SafeDecompressor> factory, NonCryptographicHashAlgorithm checksum)
        : this(factory, checksum, MaxBlockSize)
    {
    }

    public Lz4FrameDecoder(Func<SafeDecompressor> factory, NonCryptographicHashAlgorithm checksum,
        int maxDecompressedLength)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _decompressor = factory() ?? throw new ArgumentException("Factory returned no decompressor", nameof(factory));
        _checksum = checksum == null ? null : ByteBufChecksum.WrapChecksum(checksum);
        _maxDecompressedLength = maxDecompressedLength == 0 ? MaxBlockSize :
            ObjectUtil.CheckInRange(maxDecompressedLength, 0, MaxBlockSize, nameof(maxDecompressedLength));
    }

    private static SafeDecompressor DefaultFactory()
    {
        return LZ4Codec.Decode;
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf @in, IList<object> @out)
    {
        try
        {
            switch (_currentState)
            {
                case State.InitBlock:
                    if (@in.ReadableBytes() < HeaderLength)
                    {
                        break;
                    }

                    long magic = @in.ReadLong();
                    if (magic != MagicNumber)
                    {
                        throw new DecompressionException("unexpected block identifier");
                    }

                    int token = @in.ReadByte();
                    int compressionLevel = (token & 0x0F) + CompressionLevelBase;
                    int blockType = token & 0xF0;
                    int compressedLength = @in.ReadIntLE();

                    if (compressedLength < 0 || compressedLength > MaxBlockSize)
                    {
                        throw new DecompressionException(
                            $"invalid compressedLength: {compressedLength} (expected: 0-{MaxBlockSize})");
                    }

                    int decompressedLength = @in.ReadIntLE();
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

                    int currentChecksum = @in.ReadIntLE();
                    if (decompressedLength == 0 && compressedLength == 0)
                    {
                        if (currentChecksum != 0)
                        {
                            throw new DecompressionException("stream corrupted: checksum error");
                        }

                        _currentState = State.Finished;
                        _decompressor = null;
                        _checksum = null;
                        break;
                    }

                    _blockType = blockType;
                    _compressedLength = compressedLength;
                    _decompressedLength = decompressedLength;
                    _currentChecksum = currentChecksum;
                    _currentState = State.DecompressData;
                    goto case State.DecompressData;

                case State.DecompressData:
                    blockType = _blockType;
                    compressedLength = _compressedLength;
                    decompressedLength = _decompressedLength;
                    currentChecksum = _currentChecksum;

                    if (@in.ReadableBytes() < compressedLength)
                    {
                        break;
                    }

                    ByteBufChecksum checksum = _checksum;
                    ByteBuf uncompressed = null;

                    try
                    {
                        switch (blockType)
                        {
                            case BlockTypeNonCompressed:
                                // Advance the reader index only after processing the block.
                                uncompressed = @in.RetainedSlice(@in.ReaderIndex(), decompressedLength);
                                break;

                            case BlockTypeCompressed:
                                uncompressed = ctx.Alloc().Buffer(decompressedLength, decompressedLength);
                                ReadOnlySpan<byte> source = CompressionUtil.SafeNioBuffer(
                                    @in, @in.ReaderIndex(), compressedLength).Span;
                                Span<byte> destination = uncompressed.AsSpan(uncompressed.WriterIndex(), decompressedLength);
                                int actualDecompressedLength = _decompressor(source, destination);

                                if (actualDecompressedLength != decompressedLength)
                                {
                                    throw new DecompressionException(
                                        $"stream corrupted: decompressedLength({decompressedLength}) and " +
                                        $"actualDecompressedLength({actualDecompressedLength}) mismatch");
                                }

                                uncompressed.WriterIndex(uncompressed.WriterIndex() + decompressedLength);
                                break;

                            default:
                                throw new DecompressionException(
                                    $"unexpected blockType: {blockType} (expected: {BlockTypeNonCompressed} or {BlockTypeCompressed})");
                        }

                        @in.SkipBytes(compressedLength);

                        if (checksum != null)
                        {
                            CompressionUtil.CheckChecksum(checksum, uncompressed, currentChecksum);
                        }

                        @out.Add(uncompressed);
                        uncompressed = null;
                        _currentState = State.InitBlock;
                    }
                    finally
                    {
                        uncompressed?.Release();
                    }

                    break;

                case State.Finished:
                case State.Corrupted:
                    @in.SkipBytes(@in.ReadableBytes());
                    break;

                default:
                    throw new InvalidOperationException();
            }
        }
        catch (Exception)
        {
            _currentState = State.Corrupted;
            throw;
        }
    }

    public bool IsClosed()
    {
        return _currentState == State.Finished;
    }
}
