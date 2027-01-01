/*
 * Copyright 2026 The Netty Project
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
using System.IO.Compression;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// The zlib certificate compression algorithm defined by RFC 8879.
/// The shared instance is thread-safe and can be used in custom configurations.
/// </summary>
public sealed class ZlibCertificateCompressionAlgorithm : IOpenSslCertificateCompressionAlgorithm
{
    public static readonly ZlibCertificateCompressionAlgorithm INSTANCE = new();

    private const int ALGORITHM_ID = 1;
    private const int MAX_UNCOMPRESSED_CERTIFICATE_LENGTH = 0xFFFFFF;

    private ZlibCertificateCompressionAlgorithm()
    {
    }

    public byte[] Compress(IOpenSslEngine engine, byte[] uncompressedCertificate)
    {
        using var output = new MemoryStream(uncompressedCertificate.Length);
        using (var deflater = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflater.Write(uncompressedCertificate);
        }

        return output.ToArray();
    }

    public byte[] Decompress(IOpenSslEngine engine, int uncompressedLen, byte[] compressedCertificate)
    {
        if (uncompressedLen < 0 || uncompressedLen > MAX_UNCOMPRESSED_CERTIFICATE_LENGTH)
        {
            throw new InvalidDataException("uncompressed length must be between 0 and " +
                MAX_UNCOMPRESSED_CERTIFICATE_LENGTH);
        }

        // Java Inflater stops at needsDictionary(). ZLibStream reports a native error instead.
        const int FDICT = 0x20;
        if (compressedCertificate.Length >= 2 && (compressedCertificate[1] & FDICT) != 0)
        {
            throw new InvalidDataException("preset dictionary is not supported");
        }

        using var input = new CertificateInput(compressedCertificate);
        using var inflater = new ZLibStream(input, CompressionMode.Decompress);
        byte[] output = new byte[uncompressedLen];
        int offset = 0;

        while (offset < output.Length)
        {
            int length = inflater.Read(output.AsSpan(offset));
            if (length == 0)
            {
                break;
            }

            offset += length;
        }

        if (offset == 0 || offset != uncompressedLen || inflater.ReadByte() != -1 || input.Position != input.Length)
        {
            throw new InvalidDataException("decompressed certificate length does not match uncompressed length");
        }

        return output;
    }

    public int AlgorithmId()
    {
        return ALGORITHM_ID;
    }

    // ZLibStream can read ahead and has no Inflater.getRemaining(). Supply the last byte
    // separately so even a single trailing byte remains unread when the stream finishes.
    private sealed class CertificateInput : MemoryStream
    {
        internal CertificateInput(byte[] input) : base(input, writable: false)
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = Length - Position;
            if (remaining == 0 && count != 0)
            {
                throw new InvalidDataException("truncated compressed certificate");
            }

            return base.Read(buffer, offset, remaining > 1 ? Math.Min(count, (int)remaining - 1) : count);
        }
    }
}
