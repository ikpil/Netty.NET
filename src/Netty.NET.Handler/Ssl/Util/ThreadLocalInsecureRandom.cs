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
using System.Security.Cryptography;

namespace Netty.NET.Handler.Ssl.Util;

/**
 * Insecure {@link SecureRandom} which relies on {@link PlatformDependent#threadLocalRandom()} for random number
 * generation.
 */
internal sealed class ThreadLocalInsecureRandom : RandomNumberGenerator
{

    private static readonly RandomNumberGenerator INSTANCE = new ThreadLocalInsecureRandom();

    internal static RandomNumberGenerator Current()
    {
        return INSTANCE;
    }

    private ThreadLocalInsecureRandom()
    {
    }

    public override void GetBytes(byte[] bytes)
    {
        Random().NextBytes(bytes);
    }

    public override void GetBytes(byte[] data, int offset, int count)
    {
        Random().NextBytes(data.AsSpan(offset, count));
    }

    public override void GetBytes(Span<byte> data)
    {
        Random().NextBytes(data);
    }

    private static System.Random Random()
    {
        return System.Random.Shared;
    }
}
