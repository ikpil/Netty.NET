/*
 * Adapted to C# spans from com.ning:compress-lzf:1.2.1 (Apache License 2.0).
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * # Compress LZF
 *
 * This library contains efficient implementation of LZF compression format,
 * as well as additional helper classes that build on JDK-provided gzip (deflat)
 * codec.
 *
 * ## Licensing
 *
 * Library is licensed under Apache License 2.0, as per accompanying LICENSE file.
 *
 * ## Credit
 *
 * Library has been written by Tatu Saloranta (tatu.saloranta@iki.fi).
 * It was started at Ning, inc., as an official Open Source process used by
 * platform backend, but after initial versions has been developed outside of
 * Ning by supporting community.
 *
 * Other contributors include:
 *
 * * Jon Hartlaub (first versions of streaming reader/writer; unit tests)
 * * Cedrik Lime: parallel LZF implementation
 *
 * Various community members have contributed bug reports, and suggested minor
 * fixes; these can be found from file "VERSION.txt" in SCM.
 */

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;

namespace Netty.NET.Handler.Codec.Compression;

internal static class LzfChunk
{
    internal const int ByteZ = 'Z';
    internal const int ByteV = 'V';
    internal const int BlockTypeNonCompressed = 0;
    internal const int BlockTypeCompressed = 1;
    internal const int HeaderLenNotCompressed = 5;
    internal const int HeaderLenCompressed = 7;
    internal const int MaxChunkLen = 65535;
    internal const int MaxLiteral = 32;

    internal static int EstimateMaxWorkspaceSize(int inputSize)
    {
        const int fullChunk = HeaderLenCompressed + MaxChunkLen;
        const int workspace = fullChunk + (MaxChunkLen + 30) / 31;

        checked
        {
            if (inputSize <= MaxChunkLen)
            {
                return HeaderLenCompressed + 2 + inputSize + (inputSize >> 5) + (inputSize >> 6);
            }

            inputSize -= MaxChunkLen;
            if (inputSize <= MaxChunkLen)
            {
                return workspace + HeaderLenCompressed + inputSize;
            }

            int chunkCount = inputSize / MaxChunkLen;
            return workspace + chunkCount * fullChunk + HeaderLenCompressed + inputSize % MaxChunkLen;
        }
    }

    internal static int AppendNonCompressed(ReadOnlySpan<byte> input, Span<byte> output)
    {
        BinaryPrimitives.WriteUInt16BigEndian(output, ByteZ << 8 | ByteV);
        output[2] = BlockTypeNonCompressed;
        BinaryPrimitives.WriteUInt16BigEndian(output[3..], (ushort)input.Length);
        input.CopyTo(output[HeaderLenNotCompressed..]);
        return HeaderLenNotCompressed + input.Length;
    }

    internal static void DecodeChunk(ReadOnlySpan<byte> input, Span<byte> output, bool safeInstance)
    {
        int inPos = 0;
        int outPos = 0;

        // Even an empty compressed chunk must contain a control byte.
        do
        {
            if (inPos >= input.Length)
            {
                throw new InvalidDataException("Corrupt data: truncated block");
            }

            int ctrl = input[inPos++];
            if (ctrl < MaxLiteral)
            {
                int literalLen = ctrl + 1;
                if (inPos > input.Length - literalLen || outPos > output.Length - literalLen)
                {
                    throw new InvalidDataException("Corrupt data: truncated block");
                }

                input.Slice(inPos, literalLen).CopyTo(output[outPos..]);
                inPos += literalLen;
                outPos += literalLen;
                continue;
            }

            int len = ctrl >> 5;
            int distance = ((ctrl & 31) << 8) + 1;
            if (inPos > input.Length - (len == 7 ? 2 : 1))
            {
                throw new InvalidDataException("Corrupt data: truncated block");
            }

            if (len == 7)
            {
                len += input[inPos++];
            }

            distance += input[inPos++];
            int copyLength = len + 2;
            if (outPos > output.Length - copyLength || outPos < distance)
            {
                throw new InvalidDataException("Invalid back reference");
            }

            if (!safeInstance && distance >= copyLength)
            {
                output.Slice(outPos - distance, copyLength).CopyTo(output[outPos..]);
                outPos += copyLength;
            }
            else
            {
                // Overlapping references depend on the bytes just written.
                for (int i = 0; i < copyLength; i++)
                {
                    output[outPos] = output[outPos - distance];
                    outPos++;
                }
            }
        }
        while (outPos < output.Length);

        if (inPos != input.Length)
        {
            throw new InvalidDataException("Corrupt data: unexpected input amount was consumed");
        }
    }

    internal sealed class ChunkEncoder : IDisposable
    {
        private const int MaxOff = 1 << 13;
        private const int MaxRef = 264;
        private const int TailLength = 4;
        private const int MaxHashSize = 16384;
        private int[] _hashTable;

        internal ChunkEncoder()
        {
            // The non-allocating encoder sizes its table for at least one full chunk.
            _hashTable = ArrayPool<int>.Shared.Rent(MaxHashSize);
            Array.Clear(_hashTable);
        }

        public void Dispose()
        {
            if (_hashTable != null)
            {
                ArrayPool<int>.Shared.Return(_hashTable);
                _hashTable = null;
            }
        }

        internal int AppendEncodedChunk(ReadOnlySpan<byte> input, int inputPtr, Span<byte> output)
        {
            if (input.Length >= 16)
            {
                int length = TryCompress(input, inputPtr, output[HeaderLenCompressed..]);
                if (length < input.Length - 2)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(output, ByteZ << 8 | ByteV);
                    output[2] = BlockTypeCompressed;
                    BinaryPrimitives.WriteUInt16BigEndian(output[3..], (ushort)length);
                    BinaryPrimitives.WriteUInt16BigEndian(output[5..], (ushort)input.Length);
                    return HeaderLenCompressed + length;
                }
            }

            return AppendNonCompressed(input, output);
        }

        private static int Hash(int h)
        {
            return (unchecked(h * 57321) >> 9) & (MaxHashSize - 1);
        }

        private static int First(ReadOnlySpan<byte> input, int pos)
        {
            return (unchecked((sbyte)input[pos]) << 8) + input[pos + 1];
        }

        private int TryCompress(ReadOnlySpan<byte> input, int firstPos, Span<byte> output)
        {
            int inPos = 0;
            int outPos = 1;
            int seen = First(input, inPos);
            int literals = 0;
            int inEnd = input.Length - TailLength;

            while (inPos < inEnd)
            {
                seen = (seen << 8) + input[inPos + 2];
                int hash = Hash(seen);
                // Keep absolute positions in the table, but only match inside this chunk.
                int reference = _hashTable[hash] - firstPos;
                _hashTable[hash] = firstPos + inPos;

                int off = inPos - reference;
                if (reference >= inPos || reference < 0 || off > MaxOff ||
                    input[reference + 2] != input[inPos + 2] ||
                    input[reference + 1] != input[inPos + 1] || input[reference] != input[inPos])
                {
                    output[outPos++] = input[inPos++];
                    if (++literals == MaxLiteral)
                    {
                        output[outPos - MaxLiteral - 1] = MaxLiteral - 1;
                        literals = 0;
                        outPos++;
                    }

                    continue;
                }

                int maxLen = Math.Min(inEnd - inPos + 2, MaxRef);
                if (literals == 0)
                {
                    outPos--;
                }
                else
                {
                    output[outPos - literals - 1] = (byte)(literals - 1);
                    literals = 0;
                }

                int len = 3;
                while (len < maxLen && input[reference + len] == input[inPos + len])
                {
                    len++;
                }

                len -= 2;
                off--;
                if (len < 7)
                {
                    output[outPos++] = (byte)((off >> 8) + (len << 5));
                }
                else
                {
                    output[outPos++] = (byte)((off >> 8) + (7 << 5));
                    output[outPos++] = (byte)(len - 7);
                }

                output[outPos++] = (byte)off;
                outPos++;
                inPos += len;
                seen = First(input, inPos);
                seen = (seen << 8) + input[inPos + 2];
                _hashTable[Hash(seen)] = firstPos + inPos++;
                seen = (seen << 8) + input[inPos + 2];
                _hashTable[Hash(seen)] = firstPos + inPos++;
            }

            return HandleTail(input, inPos, output, outPos, literals);
        }

        private static int HandleTail(ReadOnlySpan<byte> input, int inPos, Span<byte> output, int outPos, int literals)
        {
            while (inPos < input.Length)
            {
                output[outPos++] = input[inPos++];
                if (++literals == MaxLiteral)
                {
                    output[outPos - literals - 1] = MaxLiteral - 1;
                    literals = 0;
                    outPos++;
                }
            }

            if (literals == 0)
            {
                return outPos - 1;
            }

            output[outPos - literals - 1] = (byte)(literals - 1);
            return outPos;
        }
    }
}
