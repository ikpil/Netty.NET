/*
 * Copyright 2021 The Netty Project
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

namespace Netty.NET.Handler.Codec.Compression;

// Brotli runs on the BCL System.IO.Compression.BrotliEncoder/BrotliDecoder structs, which are part of the shared
// framework since.NET Core 2.1
// (https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.brotliencoder?view=net-10.0,
// https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.brotlidecoder?view=net-10.0), instead of
// brotli4j (JNI).
public sealed class Brotli
{

    /**
     *
     * @return true when brotli4j is in the classpath
     * and native library is available on this platform and could be loaded
     */
    public static bool IsAvailable()
    {
        return true;
    }

    /**
     * Throws when brotli support is missing from the classpath or is unavailable on this platform
     * @throws Throwable a ClassNotFoundException if brotli4j is missing
     * or a UnsatisfiedLinkError if brotli4j native lib can't be loaded
     */
    public static void EnsureAvailability()
    {
    }

    /**
     * Returns {@link Throwable} of unavailability cause
     */
    public static Exception Cause()
    {
        return null;
    }

    private Brotli()
    {
    }
}
