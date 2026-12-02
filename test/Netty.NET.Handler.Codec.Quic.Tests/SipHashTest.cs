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
using System.Buffers.Binary;
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec.Quic.Tests;

public class SipHashTest
{
    // Vectors from the SipHash reference implementation using bytes FF, FE, FD, ...
    [Theory]
    [InlineData(1, 0xcad12f7b27ddb802UL)]
    [InlineData(2, 0xee020a2ca42633c2UL)]
    [InlineData(7, 0x8d2b24fa51917090UL)]
    [InlineData(9, 0x9cfba5fed13d3760UL)]
    public void HashesHighBitTailBytes(int count, ulong expected)
    {
        byte[] seed = new byte[16];
        for (int i = 0; i < seed.Length; i++)
        {
            seed[i] = (byte) i;
        }

        byte[] input = new byte[count];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (byte) (0xff - i);
        }

        SipHash hash = new SipHash(2, 4, seed);
        Assert.Equal(expected, unchecked((ulong) hash.MacHash(input)));
    }

    [Fact]
    public void HashesCompleteWordsAtAnOffset()
    {
        byte[] input = new byte[20];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (byte) i;
        }

        ReadOnlyMemory<byte> slice = new ReadOnlyMemory<byte>(input, 3, 16);
        SipHash hash = new SipHash(2, 4, new byte[16]);
        Assert.Equal(hash.MacHash(slice.ToArray()), hash.MacHash(slice));
    }


    private static readonly byte[] REFERENCE_SEED = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07,
            0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F };

    private static readonly int[][] REFERENCE_OUTPUT = {
            new[] { 0x31, 0x0e, 0x0e, 0xdd, 0x47, 0xdb, 0x6f, 0x72 },
            new[] { 0xfd, 0x67, 0xdc, 0x93, 0xc5, 0x39, 0xf8, 0x74 },
            new[] { 0x5a, 0x4f, 0xa9, 0xd9, 0x09, 0x80, 0x6c, 0x0d },
            new[] { 0x2d, 0x7e, 0xfb, 0xd7, 0x96, 0x66, 0x67, 0x85 },
            new[] { 0xb7, 0x87, 0x71, 0x27, 0xe0, 0x94, 0x27, 0xcf },
            new[] { 0x8d, 0xa6, 0x99, 0xcd, 0x64, 0x55, 0x76, 0x18 },
            new[] { 0xce, 0xe3, 0xfe, 0x58, 0x6e, 0x46, 0xc9, 0xcb },
            new[] { 0x37, 0xd1, 0x01, 0x8b, 0xf5, 0x00, 0x02, 0xab },
            new[] { 0x62, 0x24, 0x93, 0x9a, 0x79, 0xf5, 0xf5, 0x93 },
            new[] { 0xb0, 0xe4, 0xa9, 0x0b, 0xdf, 0x82, 0x00, 0x9e },
            new[] { 0xf3, 0xb9, 0xdd, 0x94, 0xc5, 0xbb, 0x5d, 0x7a },
            new[] { 0xa7, 0xad, 0x6b, 0x22, 0x46, 0x2f, 0xb3, 0xf4 },
            new[] { 0xfb, 0xe5, 0x0e, 0x86, 0xbc, 0x8f, 0x1e, 0x75 },
            new[] { 0x90, 0x3d, 0x84, 0xc0, 0x27, 0x56, 0xea, 0x14 },
            new[] { 0xee, 0xf2, 0x7a, 0x8e, 0x90, 0xca, 0x23, 0xf7 },
            new[] { 0xe5, 0x45, 0xbe, 0x49, 0x61, 0xca, 0x29, 0xa1 },
            new[] { 0xdb, 0x9b, 0xc2, 0x57, 0x7f, 0xcc, 0x2a, 0x3f },
            new[] { 0x94, 0x47, 0xbe, 0x2c, 0xf5, 0xe9, 0x9a, 0x69 },
            new[] { 0x9c, 0xd3, 0x8d, 0x96, 0xf0, 0xb3, 0xc1, 0x4b },
            new[] { 0xbd, 0x61, 0x79, 0xa7, 0x1d, 0xc9, 0x6d, 0xbb },
            new[] { 0x98, 0xee, 0xa2, 0x1a, 0xf2, 0x5c, 0xd6, 0xbe },
            new[] { 0xc7, 0x67, 0x3b, 0x2e, 0xb0, 0xcb, 0xf2, 0xd0 },
            new[] { 0x88, 0x3e, 0xa3, 0xe3, 0x95, 0x67, 0x53, 0x93 },
            new[] { 0xc8, 0xce, 0x5c, 0xcd, 0x8c, 0x03, 0x0c, 0xa8 },
            new[] { 0x94, 0xaf, 0x49, 0xf6, 0xc6, 0x50, 0xad, 0xb8 },
            new[] { 0xea, 0xb8, 0x85, 0x8a, 0xde, 0x92, 0xe1, 0xbc },
            new[] { 0xf3, 0x15, 0xbb, 0x5b, 0xb8, 0x35, 0xd8, 0x17 },
            new[] { 0xad, 0xcf, 0x6b, 0x07, 0x63, 0x61, 0x2e, 0x2f },
            new[] { 0xa5, 0xc9, 0x1d, 0xa7, 0xac, 0xaa, 0x4d, 0xde },
            new[] { 0x71, 0x65, 0x95, 0x87, 0x66, 0x50, 0xa2, 0xa6 },
            new[] { 0x28, 0xef, 0x49, 0x5c, 0x53, 0xa3, 0x87, 0xad },
            new[] { 0x42, 0xc3, 0x41, 0xd8, 0xfa, 0x92, 0xd8, 0x32 },
            new[] { 0xce, 0x7c, 0xf2, 0x72, 0x2f, 0x51, 0x27, 0x71 },
            new[] { 0xe3, 0x78, 0x59, 0xf9, 0x46, 0x23, 0xf3, 0xa7 },
            new[] { 0x38, 0x12, 0x05, 0xbb, 0x1a, 0xb0, 0xe0, 0x12 },
            new[] { 0xae, 0x97, 0xa1, 0x0f, 0xd4, 0x34, 0xe0, 0x15 },
            new[] { 0xb4, 0xa3, 0x15, 0x08, 0xbe, 0xff, 0x4d, 0x31 },
            new[] { 0x81, 0x39, 0x62, 0x29, 0xf0, 0x90, 0x79, 0x02 },
            new[] { 0x4d, 0x0c, 0xf4, 0x9e, 0xe5, 0xd4, 0xdc, 0xca },
            new[] { 0x5c, 0x73, 0x33, 0x6a, 0x76, 0xd8, 0xbf, 0x9a },
            new[] { 0xd0, 0xa7, 0x04, 0x53, 0x6b, 0xa9, 0x3e, 0x0e },
            new[] { 0x92, 0x59, 0x58, 0xfc, 0xd6, 0x42, 0x0c, 0xad },
            new[] { 0xa9, 0x15, 0xc2, 0x9b, 0xc8, 0x06, 0x73, 0x18 },
            new[] { 0x95, 0x2b, 0x79, 0xf3, 0xbc, 0x0a, 0xa6, 0xd4 },
            new[] { 0xf2, 0x1d, 0xf2, 0xe4, 0x1d, 0x45, 0x35, 0xf9 },
            new[] { 0x87, 0x57, 0x75, 0x19, 0x04, 0x8f, 0x53, 0xa9 },
            new[] { 0x10, 0xa5, 0x6c, 0xf5, 0xdf, 0xcd, 0x9a, 0xdb },
            new[] { 0xeb, 0x75, 0x09, 0x5c, 0xcd, 0x98, 0x6c, 0xd0 },
            new[] { 0x51, 0xa9, 0xcb, 0x9e, 0xcb, 0xa3, 0x12, 0xe6 },
            new[] { 0x96, 0xaf, 0xad, 0xfc, 0x2c, 0xe6, 0x66, 0xc7 },
            new[] { 0x72, 0xfe, 0x52, 0x97, 0x5a, 0x43, 0x64, 0xee },
            new[] { 0x5a, 0x16, 0x45, 0xb2, 0x76, 0xd5, 0x92, 0xa1 },
            new[] { 0xb2, 0x74, 0xcb, 0x8e, 0xbf, 0x87, 0x87, 0x0a },
            new[] { 0x6f, 0x9b, 0xb4, 0x20, 0x3d, 0xe7, 0xb3, 0x81 },
            new[] { 0xea, 0xec, 0xb2, 0xa3, 0x0b, 0x22, 0xa8, 0x7f },
            new[] { 0x99, 0x24, 0xa4, 0x3c, 0xc1, 0x31, 0x57, 0x24 },
            new[] { 0xbd, 0x83, 0x8d, 0x3a, 0xaf, 0xbf, 0x8d, 0xb7 },
            new[] { 0x0b, 0x1a, 0x2a, 0x32, 0x65, 0xd5, 0x1a, 0xea },
            new[] { 0x13, 0x50, 0x79, 0xa3, 0x23, 0x1c, 0xe6, 0x60 },
            new[] { 0x93, 0x2b, 0x28, 0x46, 0xe4, 0xd7, 0x06, 0x66 },
            new[] { 0xe1, 0x91, 0x5f, 0x5c, 0xb1, 0xec, 0xa4, 0x6c },
            new[] { 0xf3, 0x25, 0x96, 0x5c, 0xa1, 0x6d, 0x62, 0x9f },
            new[] { 0x57, 0x5f, 0xf2, 0x8e, 0x60, 0x38, 0x1b, 0xe5 },
            new[] { 0x72, 0x45, 0x06, 0xeb, 0x4c, 0x32, 0x8a, 0x95 }
    };

    private static readonly ulong[] HIGH_BIT_SIPHASH_2_4 =
    {
            0x726fdb47dd0e0e31UL, 0xcad12f7b27ddb802UL, 0xee020a2ca42633c2UL, 0xd28e1408552167dcUL,
            0x3067dad1a19df0c8UL, 0x88afd40be2916184UL, 0xe23b20781abfdf34UL, 0x8d2b24fa51917090UL,
            0x9d25fe4a6e4d49b7UL, 0x9cfba5fed13d3760UL, 0x151f179e6b380f42UL, 0xf214c1e17c4bd36cUL,
            0xb326506e3d991f3fUL, 0xf43383957f8830cbUL, 0xa5e5d48d71586bacUL, 0x3709d8375309fb8cUL,
            0x6064c6487802dfedUL, 0x1a2382bb5c87bc46UL, 0x44dfb6cbcb898803UL, 0x74b485dc5e9eda19UL,
            0x3bf470ff2cc6ea8bUL, 0x3146e0166bd50515UL, 0xb1b32251cb011b47UL, 0x39012c98e0691184UL,
            0x1f69be2606641c2eUL, 0x1d19b9456544450dUL, 0x638603a02f385403UL, 0x05ccdf4c359f0ea3UL,
            0xc009246f6f6fcdedUL, 0x6a5c20afd4fa2477UL, 0x7898b29524be27f2UL, 0xb462bba59f460fc7UL,
    };

    private static readonly ulong[] HIGH_BIT_SIPHASH_1_3 =
    {
            0xabac0158050fc4dcUL, 0x336d38979e4a286bUL, 0x8825dabba9d6513dUL, 0xd317429738140ab5UL,
            0x3315291981541962UL, 0x55abc8d58c8454b6UL, 0x4bfd1a086cea05d8UL, 0x24a42183d28800edUL,
            0x20fadea1b8200dd2UL, 0x558de27058ffa0f7UL, 0x34b9f61e293c6686UL, 0x0c5d935eb5bb3e19UL,
            0x62e4e8c0b4947beeUL, 0xd3f1a2faad7b96cbUL, 0xa3413ac38f444662UL, 0xf730e5d1f505db50UL,
            0x8d7b719a5626cabeUL, 0x0ed2b1b1d2e016a2UL, 0x1d7380831104030eUL, 0x7cc48c8088ef769fUL,
            0x65cdbb6008683d42UL, 0xb8c183fecbeca2f0UL, 0x204b6f57c02a4b66UL, 0x38f7c9c538c84cf1UL,
            0x8d01dd9d0257aab3UL, 0x2883f66f248bcaa7UL, 0x1a86471614107a27UL, 0xd823fbf2ffdb10b4UL,
            0xe757f8fd1f0f9329UL, 0x77982acee01d2cf0UL, 0xcab2c286fb2e7147UL, 0x0928840e7c9d4018UL,
    };

    public sealed class ReferenceTestParam
    {
        internal readonly byte[] input;
        internal readonly long expectedOutput;

        internal ReferenceTestParam(byte[] input, long expectedOutput)
        {
            this.input = input;
            this.expectedOutput = expectedOutput;
        }
    }

    public static IEnumerable<object[]> Params()
    {
        ReferenceTestParam[] testCases = new ReferenceTestParam[64];
        // Use little-endian as this is what is expected by the reference output.
        byte[] bb = new byte[8];

        for (int i = 0; i < testCases.Length; ++i)
        {
            byte[] input = new byte[i];

            for (int j = 0; j < input.Length; ++j)
            {
                input[j] = (byte) j;
            }

            int position = 0;

            foreach (int v in REFERENCE_OUTPUT[i])
            {
                bb[position++] = (byte) v;
            }

            testCases[i] = new ReferenceTestParam(input, BinaryPrimitives.ReadInt64LittleEndian(bb));
        }

        foreach (ReferenceTestParam testCase in testCases)
        {
            yield return new object[] { testCase };
        }
    }

    [Theory]
    [MemberData(nameof(Params), DisableDiscoveryEnumeration = true)]
    public void TestReferenceCases(ReferenceTestParam param)
    {
        SipHash hash = new SipHash(2, 4, REFERENCE_SEED);
        long h = hash.MacHash(new ReadOnlyMemory<byte>(param.input));
        Assert.Equal(param.expectedOutput, h);
    }

    [Theory]
    [MemberData(nameof(Params), DisableDiscoveryEnumeration = true)]
    public void TestReferenceCasesWithPosition(ReferenceTestParam param)
    {
        SipHash hash = new SipHash(2, 4, REFERENCE_SEED);
        // Put the input at a non-zero position of a larger buffer.
        const int position = 13;
        byte[] bytes = new byte[position + param.input.Length + 7];
        Array.Fill(bytes, (byte) 0x55);
        param.input.CopyTo(bytes, position);

        Assert.Equal(param.expectedOutput, hash.MacHash(bytes.AsMemory(position, param.input.Length)));

        ByteBuf direct = Unpooled.DirectBuffer(bytes.Length, bytes.Length);

        try
        {
            direct.WriteBytes(bytes);
            direct.SetIndex(position, position + param.input.Length);
            Assert.Equal(param.expectedOutput, hash.MacHash(direct.ReadableMemory));
            Assert.Equal(position, direct.ReaderIndex());
        }
        finally
        {
            direct.Release();
        }
    }

    [Fact]
    public void TestBytesWithHighBitSet()
    {
        SipHash hash24 = new SipHash(2, 4, REFERENCE_SEED);
        SipHash hash13 = new SipHash(1, 3, REFERENCE_SEED);

        for (int length = 0; length < HIGH_BIT_SIPHASH_2_4.Length; length++)
        {
            byte[] input = new byte[length];
            for (int i = 0; i < input.Length; i++)
            {
                input[i] = (byte) (0xFF - i);
            }

            Assert.Equal(HIGH_BIT_SIPHASH_2_4[length], unchecked((ulong) hash24.MacHash(input)));
            Assert.Equal(HIGH_BIT_SIPHASH_1_3[length], unchecked((ulong) hash13.MacHash(input)));
        }
    }

    [Fact]
    public void TestTrailingBytesWithHighBitSetAreNotIgnored()
    {
        byte[] seed = new byte[16];
        Random.Shared.NextBytes(seed);
        SipHash hash = new SipHash(1, 3, seed);

        long h1 = hash.MacHash(new byte[] { 0x80, 1 });
        long h2 = hash.MacHash(new byte[] { 0x80, 2 });
        long h3 = hash.MacHash(new byte[] { 0x80, 1, 3 });
        long h4 = hash.MacHash(new byte[] { 0x80 });
        Assert.NotEqual(h1, h2);
        Assert.NotEqual(h1, h3);
        Assert.NotEqual(h1, h4);
    }

    [Fact]
    public void TestHash()
    {
        byte[] bytes = new byte[64];
        Random.Shared.NextBytes(bytes);

        byte[] seed = new byte[16];
        Random.Shared.NextBytes(seed);
        SipHash hash = new SipHash(1, 3, seed);

        ReadOnlyMemory<byte> buffer = new ReadOnlyMemory<byte>(bytes);
        ReadOnlyMemory<byte> emptyBuffer = new ReadOnlyMemory<byte>(EmptyArrays.EMPTY_BYTES);

        long bufferHash = hash.MacHash(buffer);
        Assert.Equal(bufferHash, hash.MacHash(buffer));

        long emptyBufferHash = hash.MacHash(emptyBuffer);
        Assert.Equal(emptyBufferHash, hash.MacHash(emptyBuffer));

        Assert.NotEqual(bufferHash, emptyBufferHash);
    }
}
