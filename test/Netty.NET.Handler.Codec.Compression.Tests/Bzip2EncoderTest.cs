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

using System.IO;
using ICSharpCode.SharpZipLib.BZip2;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using static Netty.NET.Handler.Codec.Compression.Bzip2Constants;

namespace Netty.NET.Handler.Codec.Compression.Tests;

// Use SharpZipLib as an independent decoder for the compressed output.
public class Bzip2EncoderTest : AbstractEncoderTest
{

    protected override EmbeddedChannel CreateChannel()
    {
        return new EmbeddedChannel(new Bzip2Encoder(MIN_BLOCK_SIZE));
    }

    protected override ByteBuf Decompress(ByteBuf compressed, int originalLength)
    {

        byte[] decompressed = new byte[originalLength];

        using (Stream @is = new ByteBufInputStream(compressed, true))
        {
            using (BZip2InputStream bzip2Is = new BZip2InputStream(@is))
            {

                int remaining = originalLength;

                while (remaining > 0)
                {
                    int read = bzip2Is.Read(decompressed, originalLength - remaining, remaining);
                    if (read > 0)
                    {
                        remaining -= read;
                    }
                    else
                    {
                        break;
                    }
                }

                Assert.Equal(-1, bzip2Is.ReadByte());
            }
        }

        return Unpooled.WrappedBuffer(decompressed);
    }
}
