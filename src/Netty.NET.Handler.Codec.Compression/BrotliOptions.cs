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

/**
 * {@link BrotliOptions} holds {@link Encoder.Parameters} for
 * Brotli compression.
 */
public sealed class BrotliOptions : ICompressionOptions
{

    internal readonly int quality;
    internal readonly int window;
    internal readonly BrotliMode mode;

    /**
     * @see StandardCompressionOptions#brotli()
     */
    internal static readonly BrotliOptions DEFAULT = new BrotliOptions(4, 22, BrotliMode.TEXT);

    internal BrotliOptions(int quality, int window, BrotliMode mode)
    {
        if (!Brotli.IsAvailable())
        {
            throw new InvalidOperationException("Brotli is not available", Brotli.Cause());
        }

        this.quality = quality;
        this.window = window;
        this.mode = mode;
    }
}
