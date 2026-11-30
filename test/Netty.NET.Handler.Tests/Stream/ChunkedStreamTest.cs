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
using System.IO;
using Netty.NET.Buffer;
using Netty.NET.Handler.Stream;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Tests.Stream;

public class ChunkedStreamTest
{

    [Fact]
    public void WriteTest()
    {
        ChunkedStream chunkedStream = new ChunkedStream(new AvailableAtEndInputStream());

        Assert.False(chunkedStream.IsEndOfInput());
        Assert.Null(chunkedStream.ReadChunk(UnpooledByteBufAllocator.Default));
        Assert.Equal(0, chunkedStream.Progress());
        chunkedStream.Close();
        Assert.True(chunkedStream.IsEndOfInput());
        Assert.Null(chunkedStream.ReadChunk(UnpooledByteBufAllocator.Default));
    }

    private sealed class AvailableAtEndInputStream : IOStream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            return 0;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => 1;

        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
