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
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Incrementally decompresses LZF chunks produced by <see cref="LzfEncoder"/>.</summary>
[UnstableApi]
public sealed class LzfDecompressor : InputBufferingDecompressor
{
    private enum State
    {
        InitBlock,
        InitOriginalLength,
        DecompressData,
        End
    }

    private const int MagicNumber = ByteZ << 8 | ByteV;
    private State _currentState = State.InitBlock;
    private readonly bool _safeInstance;
    private int _chunkLength;
    private int _originalLength;
    private bool _isCompressed;

    internal LzfDecompressor(Builder builder, IByteBufAllocator allocator) : base(allocator)
    {
        _safeInstance = builder.safeInstance;
    }

    internal override void ProcessInput(ByteBuf buf)
    {
        switch (_currentState)
        {
            case State.InitBlock:
                if (buf.ReadableBytes() < HeaderLenNotCompressed)
                {
                    break;
                }

                int magic = buf.ReadUnsignedShort();
                if (magic != MagicNumber)
                {
                    throw new DecompressionException("unexpected block identifier");
                }

                int type = unchecked((sbyte)buf.ReadByte());
                switch (type)
                {
                    case BlockTypeNonCompressed:
                        _isCompressed = false;
                        _currentState = State.DecompressData;
                        break;

                    case BlockTypeCompressed:
                        _isCompressed = true;
                        _currentState = State.InitOriginalLength;
                        break;

                    default:
                        throw new DecompressionException(
                            $"unknown type of chunk: {type} (expected: {BlockTypeNonCompressed} or {BlockTypeCompressed})");
                }

                _chunkLength = buf.ReadUnsignedShort();
                if (_chunkLength > MaxChunkLen)
                {
                    throw new DecompressionException($"chunk length exceeds maximum: {_chunkLength} (expected: =< {MaxChunkLen})");
                }

                if (type != BlockTypeCompressed)
                {
                    break;
                }

                goto case State.InitOriginalLength;

            case State.InitOriginalLength:
                if (buf.ReadableBytes() < 2)
                {
                    break;
                }

                _originalLength = buf.ReadUnsignedShort();
                if (_originalLength > MaxChunkLen)
                {
                    throw new DecompressionException($"original length exceeds maximum: {_originalLength} (expected: =< {MaxChunkLen})");
                }

                _currentState = State.DecompressData;
                goto case State.DecompressData;

            case State.DecompressData:
                break;

            default:
                throw new InvalidOperationException();
        }
    }

    public override IDecompressor.Status GetStatus()
    {
        switch (_currentState)
        {
            case State.InitBlock:
            case State.InitOriginalLength:
                return IDecompressor.Status.NEED_INPUT;

            case State.DecompressData:
                return Available() < _chunkLength ? IDecompressor.Status.NEED_INPUT : IDecompressor.Status.NEED_OUTPUT;

            case State.End:
                return IDecompressor.Status.COMPLETE;

            default:
                throw new InvalidOperationException("Unknown state: " + _currentState);
        }
    }

    public override void EndOfInput()
    {
        if (_currentState != State.InitBlock || Available() != 0)
        {
            throw new DecompressionException("Incomplete block");
        }

        _currentState = State.End;
    }

    internal override ByteBuf ProcessOutput(ByteBuf @in)
    {
        int chunkLength = _chunkLength;
        if (@in.ReadableBytes() < chunkLength)
        {
            throw new InvalidOperationException("Not in state NEED_OUTPUT");
        }

        int originalLength = _originalLength;
        if (_isCompressed)
        {
            ReadOnlySpan<byte> input = CompressionUtil.SafeNioBuffer(@in, @in.ReaderIndex(), chunkLength).Span;
            ByteBuf uncompressed = null;

            try
            {
                uncompressed = allocator.HeapBuffer(originalLength, originalLength);
                DecodeChunk(input, uncompressed.AsSpan(uncompressed.WriterIndex(), originalLength), _safeInstance);
                uncompressed.WriterIndex(uncompressed.WriterIndex() + originalLength);
                @in.SkipBytes(chunkLength);
                _currentState = State.InitBlock;

                ByteBuf output = uncompressed;
                uncompressed = null;
                return output;
            }
            catch (InvalidDataException e)
            {
                throw new DecompressionException(e);
            }
            finally
            {
                uncompressed?.Release();
            }
        }

        _currentState = State.InitBlock;
        return @in.ReadRetainedSlice(chunkLength);
    }

    [UnstableApi]
    public static Builder CreateBuilder()
    {
        return new Builder();
    }

    [UnstableApi]
    public sealed class Builder : IDecompressor.AbstractDecompressorBuilder
    {
        internal bool safeInstance;

        internal Builder()
        {
        }

        [UnstableApi]
        public Builder SafeInstance(bool safeInstance)
        {
            this.safeInstance = safeInstance;
            return this;
        }

        [UnstableApi]
        public override IDecompressor Build(IByteBufAllocator allocator)
        {
            return new DefensiveDecompressor(new LzfDecompressor(this, allocator));
        }
    }
}
