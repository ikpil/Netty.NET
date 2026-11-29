/*
 * Copyright 2019 The Netty Project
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
using System.Security.Cryptography;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Ssl;

/**
 * This pseudorandom function (PRF) takes as input a secret, a seed, and
 * an identifying label and produces an output of arbitrary length.
 *
 * This is used by the TLS RFC to construct/deconstruct an array of bytes into
 * composite secrets.
 *
 * {@link <a href="https://tools.ietf.org/html/rfc5246">rfc5246</a>}
 */
// Normalize the input to the case-sensitive hash names that the BCL accepts.
internal sealed class PseudoRandomFunction
{

    /**
     * Constructor never to be called.
     */
    private PseudoRandomFunction()
    {
    }

    /**
     * Use a single hash function to expand a secret and seed into an
     * arbitrary quantity of output.
     *
     * P_hash(secret, seed) = HMAC_hash(secret, A(1) + seed) +
     *                        HMAC_hash(secret, A(2) + seed) +
     *                        HMAC_hash(secret, A(3) + seed) + ...
     * where + indicates concatenation.
     * A() is defined as:
     *       A(0) = seed
     *       A(i) = HMAC_hash(secret, A(i-1))
     * @param secret The starting secret to use for expansion
     * @param label An ascii string without a length byte or trailing null character.
     * @param seed The seed of the hash
     * @param length The number of bytes to return
     * @param algo the hmac algorithm to use
     * @return The expanded secrets
     * @throws IllegalArgumentException if the algo could not be found.
     */
    internal static byte[] Hash(byte[] secret, byte[] label, byte[] seed, int length, string algo)
    {
        ObjectUtil.CheckPositiveOrZero(length, "length");

        try
        {
            using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashName(algo), secret);
            if (secret.Length == 0)
            {
                throw new ArgumentException("Empty key");
            }
            /*
             * P_hash(secret, seed) = HMAC_hash(secret, A(1) + seed) +
             * HMAC_hash(secret, A(2) + seed) + HMAC_hash(secret, A(3) + seed) + ...
             * where + indicates concatenation. A() is defined as: A(0) = seed, A(i)
             * = HMAC_hash(secret, A(i-1))
             */

            int iterations = (int) Math.Ceiling(length / (double) hmac.HashLengthInBytes);
            byte[] expansion = EmptyArrays.EMPTY_BYTES;
            byte[] data = Concat(label, seed);
            byte[] A = data;

            for (int i = 0; i < iterations; i++)
            {
                A = DoFinal(hmac, A);
                expansion = Concat(expansion, DoFinal(hmac, Concat(A, data)));
            }

            return CopyOf(expansion, length);
        }
        catch (CryptographicException e)
        {
            throw new ArgumentException("Could not find algo: " + algo, e);
        }
    }

    private static HashAlgorithmName HashName(string algo)
    {
        const string prefix = "Hmac";
        string hash = algo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? algo.Substring(prefix.Length) : algo;
        return new HashAlgorithmName(hash.ToUpperInvariant());
    }

    private static byte[] DoFinal(IncrementalHash hmac, byte[] input)
    {
        hmac.AppendData(input);

        return hmac.GetHashAndReset();
    }

    private static byte[] CopyOf(byte[] original, int newLength)
    {
        byte[] copy = new byte[newLength];
        Array.Copy(original, copy, Math.Min(original.Length, newLength));
        return copy;
    }

    private static byte[] Concat(byte[] first, byte[] second)
    {
        byte[] result = CopyOf(first, first.Length + second.Length);
        Array.Copy(second, 0, result, first.Length, second.Length);
        return result;
    }
}
