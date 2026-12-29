/*
 * Copyright 2016 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */
/*
 *  Licensed to the Apache Software Foundation (ASF) under one or more
 *  contributor license agreements.  See the NOTICE file distributed with
 *  this work for additional information regarding copyright ownership.
 *  The ASF licenses this file to You under the Apache License, Version 2.0
 *  (the "License"); you may not use this file except in compliance with
 *  the License.  You may obtain a copy of the License at
 *
 *      http://www.apache.org/licenses/LICENSE-2.0
 *
 *  Unless required by applicable law or agreed to in writing, software
 *  distributed under the License is distributed on an "AS IS" BASIS,
 *  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 *  See the License for the specific language governing permissions and
 *  limitations under the License.
 */

using System;

namespace Netty.NET.Handler.Ssl.Tcnative;

// TCN_bio_bytebuffer. Only writes generated while reading need the internal queue.
internal sealed class ByteBufferBio
{
    private Memory<byte> buffer;
    private bool bufferIsSslWriteSink;
    private byte[] nonApplicationBuffer;
    private int nonApplicationBufferOffset;
    private int nonApplicationBufferLength;

    internal void Allocate(int nonApplicationBufferSize)
    {
        nonApplicationBuffer = new byte[nonApplicationBufferSize];
    }

    internal void Destroy()
    {
        ClearByteBuffer();
        nonApplicationBuffer = null;
        nonApplicationBufferOffset = 0;
        nonApplicationBufferLength = 0;
    }

    internal void SetByteBuffer(Memory<byte> bufferAddress, int maxUsableBytes, bool isSslWriteSink)
    {
        ObjectDisposedException.ThrowIf(nonApplicationBuffer == null, this);
        if (bufferAddress.Equals(default(Memory<byte>)))
        {
            throw new ArgumentNullException(nameof(bufferAddress));
        }

        if (maxUsableBytes < 0)
        {
            throw new ArgumentException("maxUsableBytes must be >= 0");
        }

        buffer = bufferAddress.Slice(0, maxUsableBytes);
        bufferIsSslWriteSink = isSslWriteSink;
    }

    internal void ClearByteBuffer()
    {
        buffer = default;
        bufferIsSslWriteSink = false;
    }

    internal int LengthByteBuffer()
    {
        return buffer.Length;
    }

    internal int LengthNonApplication()
    {
        return nonApplicationBufferLength;
    }

    internal int FlushByteBuffer()
    {
        if (nonApplicationBufferLength == 0 || !bufferIsSslWriteSink || buffer.IsEmpty)
        {
            return 0;
        }

        return FlushSslBufferToByteBuffer();
    }

    private int FlushSslBufferToByteBuffer()
    {
        int writeAmount = Math.Min(buffer.Length, nonApplicationBufferLength);
        int writeChunk = nonApplicationBuffer.Length - nonApplicationBufferOffset;
        Span<byte> destination = buffer.Span;

        if (writeAmount > writeChunk)
        {
            int newOffset = writeAmount - writeChunk;
            nonApplicationBuffer.AsSpan(nonApplicationBufferOffset, writeChunk).CopyTo(destination);
            nonApplicationBuffer.AsSpan(0, newOffset).CopyTo(destination.Slice(writeChunk));
            nonApplicationBufferOffset = newOffset;
        }
        else
        {
            nonApplicationBuffer.AsSpan(nonApplicationBufferOffset, writeAmount).CopyTo(destination);
            nonApplicationBufferOffset += writeAmount;
        }

        nonApplicationBufferLength -= writeAmount;
        buffer = buffer.Slice(writeAmount);
        if (nonApplicationBufferLength == 0)
        {
            nonApplicationBufferOffset = 0;
        }

        return writeAmount;
    }

    internal int WriteToByteBuffer(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
        {
            return 0;
        }

        if (!bufferIsSslWriteSink)
        {
            int freeSpace = nonApplicationBuffer.Length - nonApplicationBufferLength;
            if (freeSpace == 0)
            {
                return -1;
            }

            int writeAmount = Math.Min(freeSpace, input.Length);
            int startIndex = (int)(((long)nonApplicationBufferOffset + nonApplicationBufferLength)
                % nonApplicationBuffer.Length);
            int writeChunk = nonApplicationBuffer.Length - startIndex;

            if (writeAmount > writeChunk)
            {
                input.Slice(0, writeChunk).CopyTo(nonApplicationBuffer.AsSpan(startIndex));
                input.Slice(writeChunk, writeAmount - writeChunk).CopyTo(nonApplicationBuffer);
            }
            else
            {
                input.Slice(0, writeAmount).CopyTo(nonApplicationBuffer.AsSpan(startIndex));
            }

            nonApplicationBufferLength += writeAmount;
            return writeAmount;
        }

        if (buffer.IsEmpty)
        {
            return -1;
        }

        if (nonApplicationBufferLength != 0)
        {
            FlushSslBufferToByteBuffer();
            if (buffer.IsEmpty)
            {
                return -1;
            }
        }

        int written = Math.Min(buffer.Length, input.Length);
        input.Slice(0, written).CopyTo(buffer.Span);
        buffer = buffer.Slice(written);
        return written;
    }

    internal int ReadFromByteBuffer(Span<byte> output)
    {
        if (output.IsEmpty)
        {
            return 0;
        }

        if (bufferIsSslWriteSink || buffer.IsEmpty)
        {
            return -1;
        }

        int readAmount = Math.Min(buffer.Length, output.Length);
        buffer.Span.Slice(0, readAmount).CopyTo(output);
        buffer = buffer.Slice(readAmount);
        return readAmount;
    }
}
