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
using System.Buffers.Binary;
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Transport.Channels;
using SevenZip;
using SevenZip.Compression.LZMA;

namespace Netty.NET.Handler.Codec.Compression;

/// <summary>Compresses a ByteBuf using the LZMA algorithm and the LZMA file format.</summary>
public class LzmaFrameEncoder : MessageToByteEncoder<ByteBuf>
{
    private static readonly IInternalLogger Logger = InternalLoggerFactory.GetInstance(typeof(LzmaFrameEncoder));

    private const int MediumDictionarySize = 1 << 16;
    private const int MinFastBytes = 5;
    private const int MediumFastBytes = 0x20;
    private const int MaxFastBytes = 273;
    private const string DefaultMatchFinder = "BT4";
    private const int DefaultLc = 3;
    private const int DefaultLp = 0;
    private const int DefaultPb = 2;

    private readonly Encoder _encoder;
    private readonly byte _properties;
    private readonly int _littleEndianDictionarySize;
    private static bool _warningLogged;

    public LzmaFrameEncoder()
        : this(MediumDictionarySize)
    {
    }

    public LzmaFrameEncoder(int lc, int lp, int pb)
        : this(lc, lp, pb, MediumDictionarySize)
    {
    }

    public LzmaFrameEncoder(int dictionarySize)
        : this(DefaultLc, DefaultLp, DefaultPb, dictionarySize)
    {
    }

    public LzmaFrameEncoder(int lc, int lp, int pb, int dictionarySize)
        : this(lc, lp, pb, dictionarySize, false, MediumFastBytes)
    {
    }

    /// <param name="lc">Literal context bits, 0 through 8.</param>
    /// <param name="lp">Literal position bits, 0 through 4.</param>
    /// <param name="pb">Position bits, 0 through 4.</param>
    /// <param name="dictionarySize">Nonnegative dictionary size in bytes.</param>
    /// <param name="endMarkerMode">Write an optional end marker for portability.
    /// The header always includes the uncompressed size.</param>
    /// <param name="numFastBytes">Number of fast bytes, 5 through 273.</param>
    public LzmaFrameEncoder(int lc, int lp, int pb, int dictionarySize, bool endMarkerMode, int numFastBytes)
        : base(typeof(ByteBuf))
    {
        if (lc < 0 || lc > 8)
        {
            throw new ArgumentException("lc: " + lc + " (expected: 0-8)");
        }

        if (lp < 0 || lp > 4)
        {
            throw new ArgumentException("lp: " + lp + " (expected: 0-4)");
        }

        if (pb < 0 || pb > 4)
        {
            throw new ArgumentException("pb: " + pb + " (expected: 0-4)");
        }

        if (lc + lp > 4 && !_warningLogged)
        {
            Logger.Warn("The latest versions of LZMA libraries (for example, XZ Utils) " +
                        "require lc + lp <= 4. These libraries cannot decompress data that violates this requirement.");
            _warningLogged = true;
        }

        if (dictionarySize < 0)
        {
            throw new ArgumentException("dictionarySize: " + dictionarySize + " (expected: 0+)");
        }

        if (numFastBytes < MinFastBytes || numFastBytes > MaxFastBytes)
        {
            throw new ArgumentException($"numFastBytes: {numFastBytes} (expected: {MinFastBytes}-{MaxFastBytes})");
        }

        // lzma-java keeps its 4 MiB default if setDictionarySize returns false.
        int encoderDictionarySize = dictionarySize == 0 || dictionarySize > (1 << 29) ? 1 << 22 : dictionarySize;
        _encoder = new Encoder();
        _encoder.SetCoderProperties(
            new[]
            {
                CoderPropID.DictionarySize, CoderPropID.EndMarker, CoderPropID.MatchFinder,
                CoderPropID.NumFastBytes, CoderPropID.LitContextBits, CoderPropID.LitPosBits, CoderPropID.PosStateBits
            },
            new object[] { encoderDictionarySize, endMarkerMode, DefaultMatchFinder, numFastBytes, lc, lp, pb });

        _properties = (byte)((pb * 5 + lp) * 9 + lc);
        _littleEndianDictionarySize = BinaryPrimitives.ReverseEndianness(dictionarySize);
    }

    protected override void Encode(IChannelHandlerContext ctx, ByteBuf @in, ByteBuf @out)
    {
        int length = @in.ReadableBytes();

        using var bbIn = new ByteBufInputStream(@in);
        using var bbOut = new ByteBufOutputStream(@out);
        bbOut.WriteByte(_properties);
        bbOut.WriteInt32(_littleEndianDictionarySize);
        bbOut.WriteInt64(BinaryPrimitives.ReverseEndianness((long)length));

        using var output = new EncoderOutputStream(bbOut);
        _encoder.Code(bbIn, output, -1, -1, null);
    }

    protected override ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf @in, bool preferDirect)
    {
        int length = @in.ReadableBytes();
        int maxOutputLength = MaxOutputBufferLength(length);
        return ctx.Alloc().IoBuffer(maxOutputLength);
    }

    private static int MaxOutputBufferLength(int inputLength)
    {
        double factor;

        if (inputLength < 200)
        {
            factor = 1.5;
        }
        else if (inputLength < 500)
        {
            factor = 1.2;
        }
        else if (inputLength < 1000)
        {
            factor = 1.1;
        }
        else if (inputLength < 10000)
        {
            factor = 1.05;
        }
        else
        {
            factor = 1.02;
        }

        return 13 + (int)(inputLength * factor);
    }

    // SevenZip's range encoder reads Position even for a forward-only stream.
    private sealed class EncoderOutputStream(ByteBufOutputStream output) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => output.CanWrite;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => output.BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void WriteByte(byte value)
        {
            output.WriteByte(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            output.Write(buffer, offset, count);
        }

        public override void Flush()
        {
            output.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
    }
}
