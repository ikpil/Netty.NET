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
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec;

/**
 * Special {@link ByteBuf} implementation which is used by the {@link ReplayingDecoder}
 */
internal sealed class ReplayingDecoderByteBuf : ByteBuf
{
    private static readonly Signal REPLAY = ReplayingDecoder<object>.REPLAY;

    private ByteBuf buffer;
    private bool terminated;

    // Unpooled.EMPTY_BUFFER is not writeable or readable.
    internal static readonly ReplayingDecoderByteBuf EMPTY_BUFFER = new ReplayingDecoderByteBuf(Unpooled.EmptyBuffer);

    static ReplayingDecoderByteBuf()
    {
        EMPTY_BUFFER.Terminate();
    }

    internal ReplayingDecoderByteBuf() : base(int.MaxValue)
    {
    }

    internal ReplayingDecoderByteBuf(ByteBuf buffer) : base(int.MaxValue)
    {
        SetCumulation(buffer);
    }

    internal void SetCumulation(ByteBuf buffer)
    {
        this.buffer = buffer;
    }

    internal void Terminate()
    {
        terminated = true;
    }

    public override int Capacity()
    {
        if (terminated)
        {
            return buffer.Capacity();
        }
        else
        {
            return int.MaxValue;
        }
    }

    public override ByteBuf Capacity(int value)
    {
        throw Reject();
    }

    public override int MaxCapacity()
    {
        return Capacity();
    }

    public override int ReaderIndex()
    {
        return buffer.ReaderIndex();
    }

    public override ByteBuf ReaderIndex(int value)
    {
        buffer.ReaderIndex(value);
        return this;
    }

    public override int WriterIndex()
    {
        return buffer.WriterIndex();
    }

    public override ByteBuf WriterIndex(int value)
    {
        throw Reject();
    }

    public override ByteBuf SetIndex(int readerIndex, int writerIndex)
    {
        throw Reject();
    }

    public override ByteBuf Clear()
    {
        throw Reject();
    }

    public override ByteBuf MarkReaderIndex()
    {
        buffer.MarkReaderIndex();
        return this;
    }

    public override ByteBuf ResetReaderIndex()
    {
        buffer.ResetReaderIndex();
        return this;
    }

    public override ByteBuf MarkWriterIndex()
    {
        throw Reject();
    }

    public override ByteBuf ResetWriterIndex()
    {
        throw Reject();
    }

    public override IByteBufAllocator Alloc()
    {
        return buffer.Alloc();
    }

    public override bool IsReadOnly()
    {
        return false;
    }

    // CLR: Unpooled.unmodifiableBuffer(ByteBuf) is deprecated ("Use ByteBuf#asReadOnly()") and the Buffer port has no
    // such factory; ByteBuf.AsReadOnly builds the same read-only wrapper over this buffer.
    public override ByteBuf AsReadOnly()
    {
        return base.AsReadOnly();
    }

    public override bool IsDirect()
    {
        return buffer.IsDirect();
    }

    // The Buffer port replaces them with borrowed Memory (MemoryMarshal.TryGetArray) and scoped pins.

    public override bool Equals(object obj)
    {
        return ReferenceEquals(this, obj);
    }

    public override bool Equals(ByteBuf other)
    {
        return ReferenceEquals(this, other);
    }

    public override int CompareTo(ByteBuf buffer)
    {
        throw Reject();
    }

    public override ByteBuf Copy()
    {
        throw Reject();
    }

    public override ByteBuf Copy(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.Copy(index, length);
    }

    public override ByteBuf DiscardReadBytes()
    {
        throw Reject();
    }

    public override ByteBuf EnsureWritable(int writableBytes)
    {
        throw Reject();
    }

    public override int EnsureWritable(int minWritableBytes, bool force)
    {
        throw Reject();
    }

    public override ByteBuf Duplicate()
    {
        throw Reject();
    }

    public override ByteBuf RetainedDuplicate()
    {
        throw Reject();
    }

    public override bool GetBoolean(int index)
    {
        CheckIndex(index, 1);

        return buffer.GetBoolean(index);
    }

    // GetByte returns the unsigned octet, so it also is getUnsignedByte(int).
    public override byte GetByte(int index)
    {
        CheckIndex(index, 1);

        return buffer.GetByte(index);
    }

    public override ByteBuf GetBytes(int index, Span<byte> dst)
    {
        CheckIndex(index, dst.Length);

        buffer.GetBytes(index, dst);
        return this;
    }

    public override ByteBuf GetBytes(int index, ByteBuf dst, int dstIndex, int length)
    {
        CheckIndex(index, length);

        buffer.GetBytes(index, dst, dstIndex, length);
        return this;
    }

    public override ByteBuf GetBytes(int index, ByteBuf dst, int length)
    {
        throw Reject();
    }

    public override ByteBuf GetBytes(int index, ByteBuf dst)
    {
        throw Reject();
    }

    public override int GetBytes(int index, Socket @out, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> GetBytesAsync(int index, Socket @out, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int GetBytes(int index, SafeFileHandle @out, long position, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> GetBytesAsync(int index, SafeFileHandle @out, long position, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override ByteBuf GetBytes(int index, Stream @out, int length)
    {
        throw Reject();
    }

    public override ValueTask GetBytesAsync(int index, Stream @out, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int GetInt(int index)
    {
        CheckIndex(index, 4);

        return buffer.GetInt(index);
    }

    public override int GetIntLE(int index)
    {
        CheckIndex(index, 4);

        return buffer.GetIntLE(index);
    }

    public override uint GetUnsignedInt(int index)
    {
        CheckIndex(index, 4);

        return buffer.GetUnsignedInt(index);
    }

    public override uint GetUnsignedIntLE(int index)
    {
        CheckIndex(index, 4);

        return buffer.GetUnsignedIntLE(index);
    }

    public override long GetLong(int index)
    {
        CheckIndex(index, 8);

        return buffer.GetLong(index);
    }

    public override long GetLongLE(int index)
    {
        CheckIndex(index, 8);

        return buffer.GetLongLE(index);
    }

    public override int GetMedium(int index)
    {
        CheckIndex(index, 3);

        return buffer.GetMedium(index);
    }

    public override int GetMediumLE(int index)
    {
        CheckIndex(index, 3);

        return buffer.GetMediumLE(index);
    }

    public override int GetUnsignedMedium(int index)
    {
        CheckIndex(index, 3);

        return buffer.GetUnsignedMedium(index);
    }

    public override int GetUnsignedMediumLE(int index)
    {
        CheckIndex(index, 3);

        return buffer.GetUnsignedMediumLE(index);
    }

    public override short GetShort(int index)
    {
        CheckIndex(index, 2);

        return buffer.GetShort(index);
    }

    public override short GetShortLE(int index)
    {
        CheckIndex(index, 2);

        return buffer.GetShortLE(index);
    }

    public override ushort GetUnsignedShort(int index)
    {
        CheckIndex(index, 2);

        return buffer.GetUnsignedShort(index);
    }

    public override ushort GetUnsignedShortLE(int index)
    {
        CheckIndex(index, 2);

        return buffer.GetUnsignedShortLE(index);
    }

    public override char GetChar(int index)
    {
        CheckIndex(index, 2);

        return buffer.GetChar(index);
    }

    public override float GetFloat(int index)
    {
        CheckIndex(index, 4);

        return buffer.GetFloat(index);
    }

    public override double GetDouble(int index)
    {
        CheckIndex(index, 8);

        return buffer.GetDouble(index);
    }

    public override ICharSequence GetCharSequence(int index, int length, Encoding charset)
    {
        CheckIndex(index, length);

        return buffer.GetCharSequence(index, length, charset);
    }

    public override int GetHashCode()
    {
        throw Reject();
    }

    public override int IndexOf(int fromIndex, int toIndex, byte value)
    {
        if (fromIndex == toIndex)
        {
            return -1;
        }

        if (Math.Max(fromIndex, toIndex) > buffer.WriterIndex())
        {
            throw REPLAY;
        }

        return buffer.IndexOf(fromIndex, toIndex, value);
    }

    public override int BytesBefore(byte value)
    {
        int bytes = buffer.BytesBefore(value);
        if (bytes < 0)
        {
            throw REPLAY;
        }

        return bytes;
    }

    public override int BytesBefore(int length, byte value)
    {

        return BytesBefore(buffer.ReaderIndex(), length, value);
    }

    public override int BytesBefore(int index, int length, byte value)
    {
        int writerIndex = buffer.WriterIndex();
        if (index >= writerIndex)
        {
            throw REPLAY;
        }

        if (index <= writerIndex - length)
        {
            return buffer.BytesBefore(index, length, value);
        }

        int res = buffer.BytesBefore(index, writerIndex - index, value);
        if (res < 0)
        {
            throw REPLAY;
        }
        else
        {
            return res;
        }
    }

    public override int ForEachByte(Func<byte, bool> processor)
    {
        int ret = buffer.ForEachByte(processor);
        if (ret < 0)
        {
            throw REPLAY;
        }
        else
        {
            return ret;
        }
    }

    public override int ForEachByte(int index, int length, Func<byte, bool> processor)
    {
        int writerIndex = buffer.WriterIndex();
        if (index >= writerIndex)
        {
            throw REPLAY;
        }

        if (index <= writerIndex - length)
        {
            return buffer.ForEachByte(index, length, processor);
        }

        int ret = buffer.ForEachByte(index, writerIndex - index, processor);
        if (ret < 0)
        {
            throw REPLAY;
        }
        else
        {
            return ret;
        }
    }

    public override int ForEachByteDesc(Func<byte, bool> processor)
    {
        if (terminated)
        {
            return buffer.ForEachByteDesc(processor);
        }
        else
        {
            throw Reject();
        }
    }

    public override int ForEachByteDesc(int index, int length, Func<byte, bool> processor)
    {
        if (index + length > buffer.WriterIndex())
        {
            throw REPLAY;
        }

        return buffer.ForEachByteDesc(index, length, processor);
    }

    // CLR: order() and order(ByteOrder) are not ported: ByteBuf.order is @deprecated "use the Little Endian
    // accessors, e.g. getShortLE, getIntLE instead of creating a buffer with swapped endianness", and the Buffer
    // port has explicit BE/LE accessors and no SwappedByteBuf.

    public override bool IsReadable()
    {
        return !terminated || buffer.IsReadable();
    }

    public override bool IsReadable(int size)
    {
        return !terminated || buffer.IsReadable(size);
    }

    public override int ReadableBytes()
    {
        return terminated ? buffer.ReadableBytes() : int.MaxValue - buffer.ReaderIndex();
    }

    public override bool ReadBoolean()
    {
        CheckReadableBytes(1);

        return buffer.ReadBoolean();
    }

    // ReadByte returns the unsigned octet, so it also is readUnsignedByte().
    public override byte ReadByte()
    {
        CheckReadableBytes(1);

        return buffer.ReadByte();
    }

    public override ByteBuf ReadBytes(Span<byte> dst)
    {
        CheckReadableBytes(dst.Length);

        buffer.ReadBytes(dst);
        return this;
    }

    public override ByteBuf ReadBytes(ByteBuf dst, int dstIndex, int length)
    {
        CheckReadableBytes(length);

        buffer.ReadBytes(dst, dstIndex, length);
        return this;
    }

    public override ByteBuf ReadBytes(ByteBuf dst, int length)
    {
        throw Reject();
    }

    public override ByteBuf ReadBytes(ByteBuf dst)
    {
        CheckReadableBytes(dst.WritableBytes());

        buffer.ReadBytes(dst);
        return this;
    }

    public override int ReadBytes(Socket @out, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> ReadBytesAsync(Socket @out, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int ReadBytes(SafeFileHandle @out, long position, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> ReadBytesAsync(SafeFileHandle @out, long position, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override ByteBuf ReadBytes(int length)
    {
        CheckReadableBytes(length);

        return buffer.ReadBytes(length);
    }

    public override ByteBuf ReadSlice(int length)
    {
        CheckReadableBytes(length);

        return buffer.ReadSlice(length);
    }

    public override ByteBuf ReadRetainedSlice(int length)
    {
        CheckReadableBytes(length);

        return buffer.ReadRetainedSlice(length);
    }

    public override ByteBuf ReadBytes(Stream @out, int length)
    {
        throw Reject();
    }

    public override ValueTask ReadBytesAsync(Stream @out, int length, CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int ReadInt()
    {
        CheckReadableBytes(4);

        return buffer.ReadInt();
    }

    public override int ReadIntLE()
    {
        CheckReadableBytes(4);

        return buffer.ReadIntLE();
    }

    public override uint ReadUnsignedInt()
    {
        CheckReadableBytes(4);

        return buffer.ReadUnsignedInt();
    }

    public override uint ReadUnsignedIntLE()
    {
        CheckReadableBytes(4);

        return buffer.ReadUnsignedIntLE();
    }

    public override long ReadLong()
    {
        CheckReadableBytes(8);

        return buffer.ReadLong();
    }

    public override long ReadLongLE()
    {
        CheckReadableBytes(8);

        return buffer.ReadLongLE();
    }

    public override int ReadMedium()
    {
        CheckReadableBytes(3);

        return buffer.ReadMedium();
    }

    public override int ReadMediumLE()
    {
        CheckReadableBytes(3);

        return buffer.ReadMediumLE();
    }

    public override int ReadUnsignedMedium()
    {
        CheckReadableBytes(3);

        return buffer.ReadUnsignedMedium();
    }

    public override int ReadUnsignedMediumLE()
    {
        CheckReadableBytes(3);

        return buffer.ReadUnsignedMediumLE();
    }

    public override short ReadShort()
    {
        CheckReadableBytes(2);

        return buffer.ReadShort();
    }

    public override short ReadShortLE()
    {
        CheckReadableBytes(2);

        return buffer.ReadShortLE();
    }

    public override ushort ReadUnsignedShort()
    {
        CheckReadableBytes(2);

        return buffer.ReadUnsignedShort();
    }

    public override ushort ReadUnsignedShortLE()
    {
        CheckReadableBytes(2);

        return buffer.ReadUnsignedShortLE();
    }

    public override char ReadChar()
    {
        CheckReadableBytes(2);

        return buffer.ReadChar();
    }

    public override float ReadFloat()
    {
        CheckReadableBytes(4);

        return buffer.ReadFloat();
    }

    public override double ReadDouble()
    {
        CheckReadableBytes(8);

        return buffer.ReadDouble();
    }

    public override ICharSequence ReadCharSequence(int length, Encoding charset)
    {
        CheckReadableBytes(length);

        return buffer.ReadCharSequence(length, charset);
    }

    public override string ReadString(int length, Encoding charset)
    {
        CheckReadableBytes(length);

        return buffer.ReadString(length, charset);
    }

    public override ByteBuf SetBoolean(int index, bool value)
    {
        throw Reject();
    }

    public override ByteBuf SetByte(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetBytes(int index, ReadOnlySpan<byte> src)
    {
        throw Reject();
    }

    public override ByteBuf SetBytes(int index, ByteBuf src, int srcIndex, int length)
    {
        throw Reject();
    }

    public override ByteBuf SetBytes(int index, ByteBuf src, int length)
    {
        throw Reject();
    }

    public override ByteBuf SetBytes(int index, ByteBuf src)
    {
        throw Reject();
    }

    public override int SetBytes(int index, Stream @in, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> SetBytesAsync(int index, Stream @in, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override ByteBuf SetZero(int index, int length)
    {
        throw Reject();
    }

    public override int SetBytes(int index, Socket @in, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> SetBytesAsync(int index, Socket @in, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int SetBytes(int index, SafeFileHandle @in, long position, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> SetBytesAsync(int index, SafeFileHandle @in, long position, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override ByteBuf SetInt(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetIntLE(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetLong(int index, long value)
    {
        throw Reject();
    }

    public override ByteBuf SetLongLE(int index, long value)
    {
        throw Reject();
    }

    public override ByteBuf SetMedium(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetMediumLE(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetShort(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetShortLE(int index, int value)
    {
        throw Reject();
    }

    public override ByteBuf SetChar(int index, char value)
    {
        throw Reject();
    }

    public override ByteBuf SetFloat(int index, float value)
    {
        throw Reject();
    }

    public override ByteBuf SetDouble(int index, double value)
    {
        throw Reject();
    }

    public override ByteBuf SkipBytes(int length)
    {
        CheckReadableBytes(length);

        buffer.SkipBytes(length);
        return this;
    }

    public override ByteBuf Slice()
    {
        throw Reject();
    }

    public override ByteBuf RetainedSlice()
    {
        throw Reject();
    }

    public override ByteBuf Slice(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.Slice(index, length);
    }

    public override ByteBuf RetainedSlice(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.RetainedSlice(index, length);
    }

    public override ReadOnlyMemory<byte> AsReadOnlyMemory(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.AsReadOnlyMemory(index, length);
    }

    public override ReadOnlySequence<byte> AsReadOnlySequence(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.AsReadOnlySequence(index, length);
    }

    public override Memory<byte> AsMemory(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.AsMemory(index, length);
    }

    public override string ToString(int index, int length, Encoding charset)
    {
        CheckIndex(index, length);

        return buffer.ToString(index, length, charset);
    }

    public override string ToString(Encoding charsetName)
    {
        throw Reject();
    }

    public override string ToString()
    {
        return StringUtil.SimpleClassName(this) + '(' +
               "ridx=" +
               ReaderIndex().ToString(CultureInfo.InvariantCulture) +
               ", " +
               "widx=" +
               buffer.WriterIndex().ToString(CultureInfo.InvariantCulture) +
               ')';
    }


    public override bool IsWritable()
    {
        return false;
    }

    public override bool IsWritable(int size)
    {
        return false;
    }

    public override int WritableBytes()
    {
        return 0;
    }

    public override int MaxWritableBytes()
    {
        return 0;
    }

    public override ByteBuf WriteBoolean(bool value)
    {
        throw Reject();
    }

    public override ByteBuf WriteByte(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteBytes(ReadOnlySpan<byte> src)
    {
        throw Reject();
    }

    public override ByteBuf WriteBytes(ByteBuf src, int srcIndex, int length)
    {
        throw Reject();
    }

    public override ByteBuf WriteBytes(ByteBuf src, int length)
    {
        throw Reject();
    }

    public override ByteBuf WriteBytes(ByteBuf src)
    {
        throw Reject();
    }

    public override int WriteBytes(Stream @in, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> WriteBytesAsync(Stream @in, int length, CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int WriteBytes(Socket @in, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> WriteBytesAsync(Socket @in, int length, CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override int WriteBytes(SafeFileHandle @in, long position, int length)
    {
        throw Reject();
    }

    public override ValueTask<int> WriteBytesAsync(SafeFileHandle @in, long position, int length,
            CancellationToken cancellationToken = default)
    {
        throw Reject();
    }

    public override ByteBuf WriteInt(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteIntLE(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteLong(long value)
    {
        throw Reject();
    }

    public override ByteBuf WriteLongLE(long value)
    {
        throw Reject();
    }

    public override ByteBuf WriteMedium(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteMediumLE(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteZero(int length)
    {
        throw Reject();
    }

    public override ByteBuf WriteShort(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteShortLE(int value)
    {
        throw Reject();
    }

    public override ByteBuf WriteChar(char value)
    {
        throw Reject();
    }

    public override ByteBuf WriteFloat(float value)
    {
        throw Reject();
    }

    public override ByteBuf WriteDouble(double value)
    {
        throw Reject();
    }

    public override int SetCharSequence(int index, ReadOnlySpan<char> sequence, Encoding charset)
    {
        throw Reject();
    }

    public override int WriteCharSequence(ReadOnlySpan<char> sequence, Encoding charset)
    {
        throw Reject();
    }

    private new void CheckIndex(int index, int length)
    {
        if (index + length > buffer.WriterIndex())
        {
            throw REPLAY;
        }
    }

    private new void CheckReadableBytes(int readableBytes)
    {
        if (buffer.ReadableBytes() < readableBytes)
        {
            throw REPLAY;
        }
    }

    public override ByteBuf DiscardSomeReadBytes()
    {
        throw Reject();
    }

    public override int RefCnt()
    {
        return buffer.RefCnt();
    }

    public override ByteBuf Retain(int increment = 1)
    {
        throw Reject();
    }

    public override ByteBuf Touch(object hint = null)
    {
        buffer.Touch(hint);
        return this;
    }

    public override bool Release(int decrement = 1)
    {
        throw Reject();
    }

    public override ByteBuf Unwrap()
    {
        throw Reject();
    }

    private static NotSupportedException Reject()
    {
        return new NotSupportedException("not a replayable operation");
    }

    protected override Memory<byte> GetMemoryCore(int index, int length)
    {
        throw Reject();
    }

    protected override bool TryGetMemoryCore(int index, int length, out Memory<byte> memory)
    {
        throw Reject();
    }

    protected override ReadOnlyMemory<byte> GetReadOnlyMemoryCore(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.AsReadOnlyMemory(index, length);
    }

    protected override bool TryGetReadOnlyMemoryCore(int index, int length, out ReadOnlyMemory<byte> memory)
    {
        CheckIndex(index, length);

        ReadOnlySequence<byte> sequence = buffer.AsReadOnlySequence(index, length);
        if (sequence.IsSingleSegment)
        {
            memory = sequence.First;
            return true;
        }

        memory = default;
        return false;
    }

    protected override ReadOnlySequence<byte> GetReadOnlySequenceCore(int index, int length)
    {
        CheckIndex(index, length);

        return buffer.AsReadOnlySequence(index, length);
    }

    protected override void GetBytesCore(int index, Span<byte> destination)
    {
        CheckIndex(index, destination.Length);

        buffer.GetBytes(index, destination);
    }

    protected override void SetBytesCore(int index, ReadOnlySpan<byte> source)
    {
        throw Reject();
    }

    protected override void SetBytesFromIoCore(int index, ReadOnlySpan<byte> source)
    {
        throw Reject();
    }

    protected override void SetZeroCore(int index, int length)
    {
        throw Reject();
    }
}
