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
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using static Netty.NET.Handler.Codec.Compression.LzfChunk;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Decodes a stream of compressed and uncompressed LZF chunks.</summary>
public class LzfDecoder : ByteToMessageDecoder
{
    private enum State
    {
        InitBlock,
        InitOriginalLength,
        DecompressData,
        Corrupted
    }

    private const int MagicNumber = ByteZ << 8 | ByteV;
    private State _currentState = State.InitBlock;
    private readonly bool _safeInstance;
    private int _chunkLength;
    private int _originalLength;
    private bool _isCompressed;

    public LzfDecoder() : this(false)
    {
    }

    public LzfDecoder(bool safeInstance)
    {
        _safeInstance = safeInstance;
    }

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf @in, IList<object> @out)
    {
        try
        {
            switch (_currentState)
            {
                case State.InitBlock:
                    if (@in.ReadableBytes() < HeaderLenNotCompressed)
                    {
                        break;
                    }

                    int magic = @in.ReadUnsignedShort();
                    if (magic != MagicNumber)
                    {
                        throw new DecompressionException("unexpected block identifier");
                    }

                    int type = unchecked((sbyte)@in.ReadByte());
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

                    _chunkLength = @in.ReadUnsignedShort();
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
                    if (@in.ReadableBytes() < 2)
                    {
                        break;
                    }

                    _originalLength = @in.ReadUnsignedShort();
                    if (_originalLength > MaxChunkLen)
                    {
                        throw new DecompressionException($"original length exceeds maximum: {_chunkLength} (expected: =< {MaxChunkLen})");
                    }

                    _currentState = State.DecompressData;
                    goto case State.DecompressData;

                case State.DecompressData:
                    int chunkLength = _chunkLength;
                    if (@in.ReadableBytes() < chunkLength)
                    {
                        break;
                    }

                    int originalLength = _originalLength;
                    if (_isCompressed)
                    {
                        ReadOnlySpan<byte> input = CompressionUtil.SafeNioBuffer(@in, @in.ReaderIndex(), chunkLength).Span;
                        ByteBuf uncompressed = ctx.Alloc().HeapBuffer(originalLength, originalLength);
                        bool success = false;

                        try
                        {
                            DecodeChunk(input, uncompressed.AsSpan(uncompressed.WriterIndex(), originalLength), _safeInstance);
                            uncompressed.WriterIndex(uncompressed.WriterIndex() + originalLength);
                            @out.Add(uncompressed);
                            @in.SkipBytes(chunkLength);
                            success = true;
                        }
                        finally
                        {
                            if (!success)
                            {
                                uncompressed.Release();
                            }
                        }
                    }
                    else if (chunkLength > 0)
                    {
                        @out.Add(@in.ReadRetainedSlice(chunkLength));
                    }

                    _currentState = State.InitBlock;
                    break;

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
}
