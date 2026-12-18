/*
 * Copyright 2016 The Netty Project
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
using System.Buffers;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using SystemCrc32 = System.IO.Hashing.Crc32;

namespace Netty.NET.Handler.Codec.Compression;

/**
 * {@link Checksum} implementation which can directly act on a {@link ByteBuf}.
 * <p>
 * Implementations may optimize access patterns depending on if the {@link ByteBuf} is backed by a
 * byte array ({@link ByteBuf#hasArray()} is {@code true}) or not.
 */
// java.util.zip.Checksum is System.IO.Hashing.NonCryptographicHashAlgorithm, so a ByteBufChecksum can be passed
// wherever a NonCryptographicHashAlgorithm is expected. The Checksum members keep their Java names and shapes:
// update(int) is Update(int), update(byte[], int, int) is Update(byte[], int, int) and getValue() is GetValue(),
// returning the Java long; reset() is the base class's public abstract Reset(), "When overridden in a derived class,
// resets the hash computation to the initial state".
public abstract class ByteBufChecksum : NonCryptographicHashAlgorithm
{
    // CLR: the anonymous ByteProcessor is a Func<byte, bool> (the Buffer port's forEachByte processor, see
    // docs/codec-redis-porting.md); it is created in the constructor because a C# field initializer cannot reference
    // this. The Buffer port's bytes are unsigned, but update(int) uses only the low eight bits of its argument ("Updates
    // the current checksum with the specified byte", https://docs.oracle.com/en/java/javase/17/docs/api/java.base/java/util/zip/Checksum.html),
    // so the value of a negative Java byte and the same unsigned byte give the same checksum.
    private readonly Func<byte, bool> updateProcessor;

    private protected ByteBufChecksum(int hashLengthInBytes) : base(hashLengthInBytes)
    {
        updateProcessor = value =>
        {
            Update(value);
            return true;
        };
    }

    internal static ByteBufChecksum WrapChecksum(NonCryptographicHashAlgorithm checksum)
    {
        ObjectUtil.CheckNotNull(checksum, "checksum");
        if (checksum is ByteBufChecksum)
        {
            return (ByteBufChecksum) checksum;
        }

        return new JdkByteBufChecksum(checksum);
    }

    public abstract void Update(int b);

    public abstract void Update(byte[] b, int off, int len);

    public abstract long GetValue();

    public override void Append(ReadOnlySpan<byte> source)
    {
        byte[] b = new byte[Math.Min(source.Length, 4096)];

        while (!source.IsEmpty)
        {
            int length = Math.Min(source.Length, b.Length);
            source.Slice(0, length).CopyTo(b);
            Update(b, 0, length);
            source = source.Slice(length);
        }
    }

    /**
     * @see #update(byte[], int, int)
     */
    public virtual void Update(ByteBuf b, int off, int len)
    {
        if (TryGetArray(b, off, len, out ArraySegment<byte> array))
        {
            Update(array.Array, array.Offset, len);
        }
        else
        {
            b.ForEachByte(off, len, updateProcessor);
        }
    }

    private static bool TryGetArray(ByteBuf b, int off, int len, out ArraySegment<byte> array)
    {
        ReadOnlySequence<byte> range = b.AsReadOnlySequence(off, len);
        if (range.IsSingleSegment && MemoryMarshal.TryGetArray(range.First, out array))
        {
            return true;
        }

        array = default;
        return false;
    }

    private class JdkByteBufChecksum : ByteBufChecksum
    {
        protected readonly NonCryptographicHashAlgorithm checksum;

        internal JdkByteBufChecksum(NonCryptographicHashAlgorithm checksum) : base(checksum.HashLengthInBytes)
        {
            this.checksum = checksum;
        }

        public override void Update(int b)
        {
            ReadOnlySpan<byte> value = stackalloc byte[] { (byte) b };
            checksum.Append(value);
        }

        public override void Update(ByteBuf b, int off, int len)
        {
            if (TryGetArray(b, off, len, out ArraySegment<byte> array))
            {
                Update(array.Array, array.Offset, len);
            }
            else if (checksum is SystemCrc32)
            {
                ReadOnlyMemory<byte> byteBuffer = GetSafeBuffer(b, off, len);
                ((SystemCrc32) checksum).Append(byteBuffer.Span);
            }
            else if (checksum is Adler32)
            {
                ReadOnlyMemory<byte> byteBuffer = GetSafeBuffer(b, off, len);
                ((Adler32) checksum).Append(byteBuffer.Span);
            }
            else
            {
                base.Update(b, off, len);
            }
        }

        private ReadOnlyMemory<byte> GetSafeBuffer(ByteBuf b, int off, int len)
        {
            ReadOnlyMemory<byte> byteBuffer = CompressionUtil.SafeNioBuffer(b, off, len);
            // The CLR appends the borrowed span directly, so there is no version test, no copy and no scratchBuffer
            // field.
            // Work-around for https://bugs.openjdk.org/browse/JDK-8357145
            return byteBuffer;
        }

        public override void Update(byte[] b, int off, int len)
        {
            checksum.Append(new ReadOnlySpan<byte>(b, off, len));
        }

        // Any other NonCryptographicHashAlgorithm can be wrapped, updated and reset, but GetValue() throws
        // NotSupportedException: the base class only exposes the hash as bytes, whose byte order each type defines.
        public override long GetValue()
        {
            switch (checksum)
            {
                case SystemCrc32 crc32:
                    return crc32.GetCurrentHashAsUInt32();
                case Adler32 adler32:
                    return adler32.GetCurrentHashAsUInt32();
                case XxHash32 xxHash32:
                    return xxHash32.GetCurrentHashAsUInt32();
                default:
                    throw new NotSupportedException("getValue() of " + checksum.GetType().FullName +
                            ": only System.IO.Hashing.Crc32, Adler32 and XxHash32 have a documented numeric value");
            }
        }

        public override void Reset()
        {
            checksum.Reset();
        }

        protected override void GetCurrentHashCore(Span<byte> destination)
        {
            checksum.GetCurrentHash(destination);
        }
    }
}
