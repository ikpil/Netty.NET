/*
 * Copyright 2012 The Netty Project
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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Stream;

/**
 * A {@link ChunkedInput} that fetches data from an {@link InputStream} chunk by
 * chunk.
 * <p>
 * Please note that the {@link InputStream} instance that feeds data into
 * {@link ChunkedStream} must implement {@link InputStream#available()} as
 * accurately as possible, rather than using the default implementation.
 * Otherwise, {@link ChunkedStream} will generate many too small chunks or
 * block unnecessarily often.
 */
// The @Deprecated readChunk(ChannelHandlerContext) is not ported with ChunkedInput's (see IChunkedInput).
public class ChunkedStream : IChunkedInput<ByteBuf>
{

    internal const int DEFAULT_CHUNK_SIZE = 8192;

    private readonly IOStream @in;
    private int pushback = -1;
    private readonly int chunkSize;
    private long offset;
    private bool closed;

    /**
     * Creates a new instance that fetches data from the specified stream.
     */
    public ChunkedStream(IOStream @in) : this(@in, DEFAULT_CHUNK_SIZE)
    {
    }

    /**
     * Creates a new instance that fetches data from the specified stream.
     *
     * @param chunkSize the number of bytes to fetch on each
     *                  {@link #readChunk(ChannelHandlerContext)} call
     */
    public ChunkedStream(IOStream @in, int chunkSize)
    {
        ObjectUtil.CheckNotNull(@in, "in");
        ObjectUtil.CheckPositive(chunkSize, "chunkSize");

        this.@in = @in;
        this.chunkSize = chunkSize;
    }

    /**
     * Returns the number of transferred bytes.
     */
    public virtual long TransferredBytes()
    {
        return offset;
    }

    public virtual bool IsEndOfInput()
    {
        if (closed)
        {
            return true;
        }
        if (Available() > 0)
        {
            return false;
        }

        int b = @in.ReadByte();
        if (b < 0)
        {
            return true;
        }
        else
        {
            pushback = b;
            return false;
        }
    }

    public virtual void Close()
    {
        closed = true;
        @in.Close();
    }

    public virtual ByteBuf ReadChunk(IByteBufAllocator allocator)
    {
        if (IsEndOfInput())
        {
            return null;
        }

        int availableBytes = Available();
        int chunkSize;

        if (availableBytes <= 0)
        {
            chunkSize = this.chunkSize;
        }
        else
        {
            chunkSize = Math.Min(this.chunkSize, Available());
        }

        bool release = true;
        ByteBuf buffer = allocator.Buffer(chunkSize);

        try
        {
            // transfer to buffer
            int written = WriteBytes(buffer, chunkSize);
            if (written < 0)
            {
                return null;
            }

            offset += written;
            release = false;
            return buffer;
        }
        finally
        {
            if (release)
            {
                buffer.Release();
            }
        }
    }

    public virtual long Length()
    {
        return -1;
    }

    public virtual long Progress()
    {
        return offset;
    }

    private int Available()
    {
        long available = pushback >= 0 ? 1 : 0;

        if (@in.CanSeek)
        {
            available += Math.Max(0L, @in.Length - @in.Position);
        }

        return (int) Math.Min(available, int.MaxValue);
    }

    private int WriteBytes(ByteBuf buffer, int length)
    {
        int avail = 0;

        if (pushback >= 0)
        {
            buffer.WriteByte(pushback);
            pushback = -1;
            avail = 1;
            length--;
        }

        if (length > 0)
        {
            int read = buffer.WriteBytes(@in, length);
            if (read == 0)
            {
                return avail == 0 ? -1 : avail;
            }

            return avail + read;
        }

        return avail;
    }
}
