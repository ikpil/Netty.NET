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
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Microsoft.Win32.SafeHandles;
using Netty.NET.Common;

namespace Netty.NET.Buffer.Tests;

// Verify public entry/arguments against a throwing composite, separately from the
// existing ordinary-value matrix. A different nested call is an observable failure.
public class WrappedCompositeByteBufDispatchTest
{
    private sealed class DispatchFailure : Exception
    {
    }
    private sealed class Tracker : IResourceLeakTracker<ByteBuf>
    {
        internal ByteBuf Expected;
        internal int Records, Closes;
        public void Record()
        {
            ++Records;
        }

        public void Record(object hint)
        {
            ++Records;
        }

        public bool Close(ByteBuf value)
        {
            Assert.Same(Expected, value);
            ++Closes;
            return true;
        }
    }
    private sealed class Context : IDisposable
    {
        internal readonly NativeMemoryAllocator Native = new();
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly byte[] Bytes = [1, 2, 3, 4, 5, 6, 7, 8];
        internal readonly MemoryStream Stream = new(new byte[64]);
        internal readonly Socket Socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        internal readonly SafeFileHandle File = new(nint.Zero, false);
        internal readonly Tracker Tracker = new();
        internal readonly Probe Root;
        internal readonly CompositeByteBuf Buffer;
        internal readonly ByteBuf Peer;
        internal readonly ByteBuf[] Batch;
        private readonly ByteBuf[] _components;
        internal Context(bool direct, int form)
        {
            var allocator = new UnpooledByteBufAllocator(direct, Native);

            ByteBuf Data(int length)
            {
                ByteBuf b = allocator.Buffer(length, length);

                for (int i = 0; i < length; ++i)
                {
                    b.WriteByte(i + 1);
                }

                return b;
            }

            _components = [Data(8), Data(0), Data(24), Data(32)];
            Peer = Data(64);
            Peer.SetIndex(1, 17);
            Batch = [Data(8), Data(8)];
            Root = new Probe(allocator, direct, _components);
            Root.C = this;
            Root.SetIndex(3, 40);
            Buffer = form switch
            {
                0 => new WrappedCompositeByteBuf(Root),
                1 => new SimpleLeakAwareCompositeByteBuf(Root, Tracker),
                2 => new WrappedCompositeByteBuf(new WrappedCompositeByteBuf(Root)),
                3 => new SimpleLeakAwareCompositeByteBuf(new WrappedCompositeByteBuf(Root), Tracker),
                _ => new AdvancedLeakAwareCompositeByteBuf(Root, Tracker)
            };
            Tracker.Expected = Buffer.Unwrap();
        }

        public void Dispose()
        {
            if (Buffer.RefCnt() > 0)
            {
                Buffer.Release();
            }

            foreach (ByteBuf b in _components)
            {
                if (b.RefCnt() > 0)
                {
                    b.Release();
                }
            }

            if (Peer.RefCnt() > 0)
            {
                Peer.Release();
            }

            foreach (ByteBuf b in Batch)
            {
                if (b.RefCnt() > 0)
                {
                    b.Release();
                }
            }

            Stream.Dispose();
            Socket.Dispose();
            File.Dispose();
            Cancellation.Dispose();
            Assert.Equal(0, Native.ReservedBytes);
        }
    }
    private sealed class Probe(IByteBufAllocator allocator, bool direct, ByteBuf[] components)
        : CompositeByteBuf(allocator, direct, 16, components)
    {
        internal Context C;
        internal readonly DispatchFailure Failure = new();
        internal readonly List<string> Calls = [];
        private void Visit(string method)
        {
            Calls.Add(method);
        }

    public override Memory<byte> AsMemory(int index, int length)
    {
        Visit("AsMemory(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override Span<byte> AsSpan(int index, int length)
    {
        Visit("AsSpan(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override byte GetByte(int index)
    {
        Visit("GetByte(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override bool GetBoolean(int index)
    {
        Visit("GetBoolean(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetByte(int index, int value)
    {
        Visit("SetByte(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override ByteBuf SetBoolean(int index, bool value)
    {
        Visit("SetBoolean(int,bool)");
        Assert.Equal(3, index);
        Assert.True(value);
        throw Failure;
    }

    public override short GetShort(int index)
    {
        Visit("GetShort(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetShort(int index, int value)
    {
        Visit("SetShort(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override short GetShortLE(int index)
    {
        Visit("GetShortLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetShortLE(int index, int value)
    {
        Visit("SetShortLE(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int GetInt(int index)
    {
        Visit("GetInt(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetInt(int index, int value)
    {
        Visit("SetInt(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int GetIntLE(int index)
    {
        Visit("GetIntLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetIntLE(int index, int value)
    {
        Visit("SetIntLE(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override long GetLong(int index)
    {
        Visit("GetLong(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetLong(int index, long value)
    {
        Visit("SetLong(int,long)");
        Assert.Equal(3, index);
        Assert.Equal(81985529216486895L, value);
        throw Failure;
    }

    public override long GetLongLE(int index)
    {
        Visit("GetLongLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetLongLE(int index, long value)
    {
        Visit("SetLongLE(int,long)");
        Assert.Equal(3, index);
        Assert.Equal(81985529216486895L, value);
        throw Failure;
    }

    public override int GetUnsignedMedium(int index)
    {
        Visit("GetUnsignedMedium(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override int GetUnsignedMediumLE(int index)
    {
        Visit("GetUnsignedMediumLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override int GetMedium(int index)
    {
        Visit("GetMedium(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override int GetMediumLE(int index)
    {
        Visit("GetMediumLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetMedium(int index, int value)
    {
        Visit("SetMedium(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override ByteBuf SetMediumLE(int index, int value)
    {
        Visit("SetMediumLE(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override ushort GetUnsignedShort(int index)
    {
        Visit("GetUnsignedShort(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ushort GetUnsignedShortLE(int index)
    {
        Visit("GetUnsignedShortLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override uint GetUnsignedInt(int index)
    {
        Visit("GetUnsignedInt(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override uint GetUnsignedIntLE(int index)
    {
        Visit("GetUnsignedIntLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override char GetChar(int index)
    {
        Visit("GetChar(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetChar(int index, char value)
    {
        Visit("SetChar(int,char)");
        Assert.Equal(3, index);
        Assert.Equal('\u00E9', value);
        throw Failure;
    }

    public override float GetFloat(int index)
    {
        Visit("GetFloat(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override float GetFloatLE(int index)
    {
        Visit("GetFloatLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override double GetDouble(int index)
    {
        Visit("GetDouble(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override double GetDoubleLE(int index)
    {
        Visit("GetDoubleLE(int)");
        Assert.Equal(3, index);
        throw Failure;
    }

    public override ByteBuf SetFloat(int index, float value)
    {
        Visit("SetFloat(int,float)");
        Assert.Equal(3, index);
        Assert.Equal(1.25f, value);
        throw Failure;
    }

    public override ByteBuf SetFloatLE(int index, float value)
    {
        Visit("SetFloatLE(int,float)");
        Assert.Equal(3, index);
        Assert.Equal(1.25f, value);
        throw Failure;
    }

    public override ByteBuf SetDouble(int index, double value)
    {
        Visit("SetDouble(int,double)");
        Assert.Equal(3, index);
        Assert.Equal(1.25d, value);
        throw Failure;
    }

    public override ByteBuf SetDoubleLE(int index, double value)
    {
        Visit("SetDoubleLE(int,double)");
        Assert.Equal(3, index);
        Assert.Equal(1.25d, value);
        throw Failure;
    }

    public override byte ReadByte()
    {
        Visit("ReadByte()");
        throw Failure;
    }

    public override ByteBuf WriteByte(int value)
    {
        Visit("WriteByte(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override bool ReadBoolean()
    {
        Visit("ReadBoolean()");
        throw Failure;
    }

    public override ByteBuf WriteBoolean(bool value)
    {
        Visit("WriteBoolean(bool)");
        Assert.True(value);
        throw Failure;
    }

    public override short ReadShort()
    {
        Visit("ReadShort()");
        throw Failure;
    }

    public override ByteBuf WriteShort(int value)
    {
        Visit("WriteShort(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override short ReadShortLE()
    {
        Visit("ReadShortLE()");
        throw Failure;
    }

    public override ByteBuf WriteShortLE(int value)
    {
        Visit("WriteShortLE(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int ReadMedium()
    {
        Visit("ReadMedium()");
        throw Failure;
    }

    public override ByteBuf WriteMedium(int value)
    {
        Visit("WriteMedium(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int ReadMediumLE()
    {
        Visit("ReadMediumLE()");
        throw Failure;
    }

    public override ByteBuf WriteMediumLE(int value)
    {
        Visit("WriteMediumLE(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int ReadInt()
    {
        Visit("ReadInt()");
        throw Failure;
    }

    public override ByteBuf WriteInt(int value)
    {
        Visit("WriteInt(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override int ReadIntLE()
    {
        Visit("ReadIntLE()");
        throw Failure;
    }

    public override ByteBuf WriteIntLE(int value)
    {
        Visit("WriteIntLE(int)");
        Assert.Equal(305419896, value);
        throw Failure;
    }

    public override long ReadLong()
    {
        Visit("ReadLong()");
        throw Failure;
    }

    public override ByteBuf WriteLong(long value)
    {
        Visit("WriteLong(long)");
        Assert.Equal(81985529216486895L, value);
        throw Failure;
    }

    public override long ReadLongLE()
    {
        Visit("ReadLongLE()");
        throw Failure;
    }

    public override ByteBuf WriteLongLE(long value)
    {
        Visit("WriteLongLE(long)");
        Assert.Equal(81985529216486895L, value);
        throw Failure;
    }

    public override float ReadFloat()
    {
        Visit("ReadFloat()");
        throw Failure;
    }

    public override ByteBuf WriteFloat(float value)
    {
        Visit("WriteFloat(float)");
        Assert.Equal(1.25f, value);
        throw Failure;
    }

    public override float ReadFloatLE()
    {
        Visit("ReadFloatLE()");
        throw Failure;
    }

    public override ByteBuf WriteFloatLE(float value)
    {
        Visit("WriteFloatLE(float)");
        Assert.Equal(1.25f, value);
        throw Failure;
    }

    public override double ReadDouble()
    {
        Visit("ReadDouble()");
        throw Failure;
    }

    public override ByteBuf WriteDouble(double value)
    {
        Visit("WriteDouble(double)");
        Assert.Equal(1.25d, value);
        throw Failure;
    }

    public override double ReadDoubleLE()
    {
        Visit("ReadDoubleLE()");
        throw Failure;
    }

    public override ByteBuf WriteDoubleLE(double value)
    {
        Visit("WriteDoubleLE(double)");
        Assert.Equal(1.25d, value);
        throw Failure;
    }

    public override ushort ReadUnsignedShort()
    {
        Visit("ReadUnsignedShort()");
        throw Failure;
    }

    public override ushort ReadUnsignedShortLE()
    {
        Visit("ReadUnsignedShortLE()");
        throw Failure;
    }

    public override uint ReadUnsignedInt()
    {
        Visit("ReadUnsignedInt()");
        throw Failure;
    }

    public override uint ReadUnsignedIntLE()
    {
        Visit("ReadUnsignedIntLE()");
        throw Failure;
    }

    public override int ReadUnsignedMedium()
    {
        Visit("ReadUnsignedMedium()");
        throw Failure;
    }

    public override int ReadUnsignedMediumLE()
    {
        Visit("ReadUnsignedMediumLE()");
        throw Failure;
    }

    public override char ReadChar()
    {
        Visit("ReadChar()");
        throw Failure;
    }

    public override ByteBuf WriteChar(char value)
    {
        Visit("WriteChar(char)");
        Assert.Equal('\u00E9', value);
        throw Failure;
    }

    public override ByteBuf SkipBytes(int length)
    {
        Visit("SkipBytes(int)");
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf GetBytes(int index, Span<byte> destination)
    {
        Visit("GetBytes(int,Span<byte>)");
        Assert.Equal(3, index);
        Assert.Equal(4, destination.Length);
            Assert.True(destination.Overlaps(C.Bytes.AsSpan(2, 4)));
        throw Failure;
    }

    public override ByteBuf SetBytes(int index, ReadOnlySpan<byte> source)
    {
        Visit("SetBytes(int,ReadOnlySpan<byte>)");
        Assert.Equal(3, index);
        Assert.Equal(4, source.Length);
            Assert.True(source.Overlaps(C.Bytes.AsSpan(2, 4)));
        throw Failure;
    }

    public override ByteBuf ReadBytes(Span<byte> destination)
    {
        Visit("ReadBytes(Span<byte>)");
        Assert.Equal(4, destination.Length);
            Assert.True(destination.Overlaps(C.Bytes.AsSpan(2, 4)));
        throw Failure;
    }

    public override ByteBuf WriteBytes(ReadOnlySpan<byte> source)
    {
        Visit("WriteBytes(ReadOnlySpan<byte>)");
        Assert.Equal(4, source.Length);
            Assert.True(source.Overlaps(C.Bytes.AsSpan(2, 4)));
        throw Failure;
    }

    public override ByteBuf GetBytes(int index, ByteBuf destination, int destinationIndex, int length)
    {
        Visit("GetBytes(int,ByteBuf,int,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, destination);
        Assert.Equal(5, destinationIndex);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf SetBytes(int index, ByteBuf source, int sourceIndex, int length)
    {
        Visit("SetBytes(int,ByteBuf,int,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, source);
        Assert.Equal(2, sourceIndex);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf ReadBytes(ByteBuf destination, int length)
    {
        Visit("ReadBytes(ByteBuf,int)");
        Assert.Same(C.Peer, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf WriteBytes(ByteBuf source, int length)
    {
        Visit("WriteBytes(ByteBuf,int)");
        Assert.Same(C.Peer, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int GetBytes(int index, Socket destination, int length)
    {
        Visit("GetBytes(int,Socket,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Socket, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask<int> GetBytesAsync(int index, Socket destination, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("GetBytesAsync(int,Socket,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.Socket, destination);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override int SetBytes(int index, Socket source, int length)
    {
        Visit("SetBytes(int,Socket,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Socket, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask<int> SetBytesAsync(int index, Socket source, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("SetBytesAsync(int,Socket,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.Socket, source);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override int ReadBytes(Socket destination, int length)
    {
        Visit("ReadBytes(Socket,int)");
        Assert.Same(C.Socket, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask<int> ReadBytesAsync(Socket destination, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("ReadBytesAsync(Socket,int,CancellationToken)");
        Assert.Same(C.Socket, destination);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override int WriteBytes(Socket source, int length)
    {
        Visit("WriteBytes(Socket,int)");
        Assert.Same(C.Socket, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask<int> WriteBytesAsync(Socket source, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("WriteBytesAsync(Socket,int,CancellationToken)");
        Assert.Same(C.Socket, source);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override int GetBytes(int index, SafeFileHandle destination, long position, int length)
    {
        Visit("GetBytes(int,SafeFileHandle,long,int)");
        Assert.Equal(3, index);
        Assert.Same(C.File, destination);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int SetBytes(int index, SafeFileHandle source, long position, int length)
    {
        Visit("SetBytes(int,SafeFileHandle,long,int)");
        Assert.Equal(3, index);
        Assert.Same(C.File, source);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int ReadBytes(SafeFileHandle destination, long position, int length)
    {
        Visit("ReadBytes(SafeFileHandle,long,int)");
        Assert.Same(C.File, destination);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int WriteBytes(SafeFileHandle source, long position, int length)
    {
        Visit("WriteBytes(SafeFileHandle,long,int)");
        Assert.Same(C.File, source);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask<int> GetBytesAsync(int index, SafeFileHandle destination, long position, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("GetBytesAsync(int,SafeFileHandle,long,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.File, destination);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask<int> SetBytesAsync(int index, SafeFileHandle source, long position, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("SetBytesAsync(int,SafeFileHandle,long,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.File, source);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask<int> ReadBytesAsync(SafeFileHandle destination, long position, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("ReadBytesAsync(SafeFileHandle,long,int,CancellationToken)");
        Assert.Same(C.File, destination);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask<int> WriteBytesAsync(SafeFileHandle source, long position, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("WriteBytesAsync(SafeFileHandle,long,int,CancellationToken)");
        Assert.Same(C.File, source);
        Assert.Equal(11L, position);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ReadOnlyMemory<byte> AsReadOnlyMemory(int index, int length)
    {
        Visit("AsReadOnlyMemory(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ReadOnlySpan<byte> AsReadOnlySpan(int index, int length)
    {
        Visit("AsReadOnlySpan(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ReadOnlySequence<byte> AsReadOnlySequence(int index, int length)
    {
        Visit("AsReadOnlySequence(int,int)");
        Assert.Equal(3, index);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf GetBytes(int index, Stream destination, int length)
    {
        Visit("GetBytes(int,Stream,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Stream, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int SetBytes(int index, Stream source, int length)
    {
        Visit("SetBytes(int,Stream,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Stream, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf ReadBytes(Stream destination, int length)
    {
        Visit("ReadBytes(Stream,int)");
        Assert.Same(C.Stream, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override int WriteBytes(Stream source, int length)
    {
        Visit("WriteBytes(Stream,int)");
        Assert.Same(C.Stream, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ValueTask GetBytesAsync(int index, Stream destination, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("GetBytesAsync(int,Stream,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.Stream, destination);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask<int> SetBytesAsync(int index, Stream source, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("SetBytesAsync(int,Stream,int,CancellationToken)");
        Assert.Equal(3, index);
        Assert.Same(C.Stream, source);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask ReadBytesAsync(Stream destination, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("ReadBytesAsync(Stream,int,CancellationToken)");
        Assert.Same(C.Stream, destination);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ValueTask<int> WriteBytesAsync(Stream source, int length,
        CancellationToken cancellationToken = default)
    {
        Visit("WriteBytesAsync(Stream,int,CancellationToken)");
        Assert.Same(C.Stream, source);
        Assert.Equal(4, length);
        Assert.Equal(C.Cancellation.Token, cancellationToken);
        throw Failure;
    }

    public override ByteBuf GetBytes(int index, ByteBuf destination)
    {
        Visit("GetBytes(int,ByteBuf)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, destination);
        throw Failure;
    }

    public override ByteBuf GetBytes(int index, ByteBuf destination, int length)
    {
        Visit("GetBytes(int,ByteBuf,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, destination);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf SetBytes(int index, ByteBuf source)
    {
        Visit("SetBytes(int,ByteBuf)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, source);
        throw Failure;
    }

    public override ByteBuf SetBytes(int index, ByteBuf source, int length)
    {
        Visit("SetBytes(int,ByteBuf,int)");
        Assert.Equal(3, index);
        Assert.Same(C.Peer, source);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf ReadBytes(ByteBuf destination)
    {
        Visit("ReadBytes(ByteBuf)");
        Assert.Same(C.Peer, destination);
        throw Failure;
    }

    public override ByteBuf ReadBytes(ByteBuf destination, int destinationIndex, int length)
    {
        Visit("ReadBytes(ByteBuf,int,int)");
        Assert.Same(C.Peer, destination);
        Assert.Equal(5, destinationIndex);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override ByteBuf WriteBytes(ByteBuf source)
    {
        Visit("WriteBytes(ByteBuf)");
        Assert.Same(C.Peer, source);
        throw Failure;
    }

    public override ByteBuf WriteBytes(ByteBuf source, int sourceIndex, int length)
    {
        Visit("WriteBytes(ByteBuf,int,int)");
        Assert.Same(C.Peer, source);
        Assert.Equal(2, sourceIndex);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override CompositeByteBuf AddComponent(ByteBuf buffer, bool increaseWriterIndex = false)
    {
        Visit("AddComponent(ByteBuf,bool)");
        Assert.Same(C.Peer, buffer);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf AddComponent(int componentIndex, ByteBuf buffer, bool increaseWriterIndex = false)
    {
        Visit("AddComponent(int,ByteBuf,bool)");
        Assert.Equal(1, componentIndex);
        Assert.Same(C.Peer, buffer);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf RemoveComponent(int componentIndex)
    {
        Visit("RemoveComponent(int)");
        Assert.Equal(1, componentIndex);
        throw Failure;
    }

    public override CompositeByteBuf RemoveComponents(int componentIndex, int numComponents)
    {
        Visit("RemoveComponents(int,int)");
        Assert.Equal(1, componentIndex);
        Assert.Equal(2, numComponents);
        throw Failure;
    }

    public override IReadOnlyList<ByteBuf> Decompose(int offset, int length)
    {
        Visit("Decompose(int,int)");
        Assert.Equal(4, offset);
        Assert.Equal(4, length);
        throw Failure;
    }

    public override CompositeByteBuf Consolidate()
    {
        Visit("Consolidate()");
        throw Failure;
    }

    public override CompositeByteBuf Consolidate(int componentIndex, int numComponents)
    {
        Visit("Consolidate(int,int)");
        Assert.Equal(1, componentIndex);
        Assert.Equal(2, numComponents);
        throw Failure;
    }

    public override CompositeByteBuf DiscardReadComponents()
    {
        Visit("DiscardReadComponents()");
        throw Failure;
    }

    public override CompositeByteBuf AddComponents(params ByteBuf[] buffers)
    {
        Visit("AddComponents(ByteBuf[])");
        Assert.Same(C.Batch, buffers);
        throw Failure;
    }

    public override CompositeByteBuf AddComponents(ByteBuf[] buffers, bool increaseWriterIndex)
    {
        Visit("AddComponents(ByteBuf[],bool)");
        Assert.Same(C.Batch, buffers);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf AddComponents(int componentIndex, ByteBuf[] buffers, bool increaseWriterIndex = false)
    {
        Visit("AddComponents(int,ByteBuf[],bool)");
        Assert.Equal(1, componentIndex);
        Assert.Same(C.Batch, buffers);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf AddComponents(IEnumerable<ByteBuf> buffers, bool increaseWriterIndex = false)
    {
        Visit("AddComponents(IEnumerable<ByteBuf>,bool)");
        Assert.Same((IEnumerable<ByteBuf>)C.Batch, buffers);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf AddComponents(int componentIndex, IEnumerable<ByteBuf> buffers, bool increaseWriterIndex = false)
    {
        Visit("AddComponents(int,IEnumerable<ByteBuf>,bool)");
        Assert.Equal(1, componentIndex);
        Assert.Same((IEnumerable<ByteBuf>)C.Batch, buffers);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override CompositeByteBuf AddFlattenedComponents(ByteBuf buffer, bool increaseWriterIndex = false)
    {
        Visit("AddFlattenedComponents(ByteBuf,bool)");
        Assert.Same(C.Peer, buffer);
        Assert.True(increaseWriterIndex);
        throw Failure;
    }

    public override IEnumerator<ByteBuf> GetEnumerator()
    {
        Visit("GetEnumerator()");
        throw Failure;
    }
    }
    public static IEnumerable<object[]> Cases()
    {
        foreach (bool direct in new[] { false, true })
        {
            for (int form = 0; form < 5; ++form)
            {
                for (int operation = 0; operation < 133; ++operation)
                {
                    yield return [direct, form, operation];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void PublicOperationsPreserveWrappedEntryArgumentsAndFailureWithoutChangingIndices(bool direct, int form, int operation)
    {
        using var c = new Context(direct, form);
        c.Root.MarkReaderIndex().MarkWriterIndex();
        Assert.Same(c.Root.Failure, Assert.Throws<DispatchFailure>(() => Request(c, operation)));
        string method = Assert.Single(c.Root.Calls);
        Assert.Equal(Signatures[operation], method);
        Assert.Equal((3, 40, 1), (c.Root.ReaderIndex(), c.Root.WriterIndex(), c.Root.RefCnt()));
        c.Root.SetIndex(4, 41).ResetWriterIndex().ResetReaderIndex();
        Assert.Equal((3, 40), (c.Root.ReaderIndex(), c.Root.WriterIndex()));
        Assert.Equal(form == 4 ? 1 : 0, c.Tracker.Records);
        Assert.Equal(0, c.Tracker.Closes);
        c.Dispose();
        Assert.Equal(form is 1 or 3 or 4 ? 1 : 0, c.Tracker.Closes);
    }
    private static readonly string[] Signatures =
    [
        "AsMemory(int,int)",
        "AsSpan(int,int)",
        "GetByte(int)",
        "GetBoolean(int)",
        "SetByte(int,int)",
        "SetBoolean(int,bool)",
        "GetShort(int)",
        "SetShort(int,int)",
        "GetShortLE(int)",
        "SetShortLE(int,int)",
        "GetInt(int)",
        "SetInt(int,int)",
        "GetIntLE(int)",
        "SetIntLE(int,int)",
        "GetLong(int)",
        "SetLong(int,long)",
        "GetLongLE(int)",
        "SetLongLE(int,long)",
        "GetUnsignedMedium(int)",
        "GetUnsignedMediumLE(int)",
        "GetMedium(int)",
        "GetMediumLE(int)",
        "SetMedium(int,int)",
        "SetMediumLE(int,int)",
        "GetUnsignedShort(int)",
        "GetUnsignedShortLE(int)",
        "GetUnsignedInt(int)",
        "GetUnsignedIntLE(int)",
        "GetChar(int)",
        "SetChar(int,char)",
        "GetFloat(int)",
        "GetFloatLE(int)",
        "GetDouble(int)",
        "GetDoubleLE(int)",
        "SetFloat(int,float)",
        "SetFloatLE(int,float)",
        "SetDouble(int,double)",
        "SetDoubleLE(int,double)",
        "ReadByte()",
        "WriteByte(int)",
        "ReadBoolean()",
        "WriteBoolean(bool)",
        "ReadShort()",
        "WriteShort(int)",
        "ReadShortLE()",
        "WriteShortLE(int)",
        "ReadMedium()",
        "WriteMedium(int)",
        "ReadMediumLE()",
        "WriteMediumLE(int)",
        "ReadInt()",
        "WriteInt(int)",
        "ReadIntLE()",
        "WriteIntLE(int)",
        "ReadLong()",
        "WriteLong(long)",
        "ReadLongLE()",
        "WriteLongLE(long)",
        "ReadFloat()",
        "WriteFloat(float)",
        "ReadFloatLE()",
        "WriteFloatLE(float)",
        "ReadDouble()",
        "WriteDouble(double)",
        "ReadDoubleLE()",
        "WriteDoubleLE(double)",
        "ReadUnsignedShort()",
        "ReadUnsignedShortLE()",
        "ReadUnsignedInt()",
        "ReadUnsignedIntLE()",
        "ReadUnsignedMedium()",
        "ReadUnsignedMediumLE()",
        "ReadChar()",
        "WriteChar(char)",
        "SkipBytes(int)",
        "GetBytes(int,Span<byte>)",
        "SetBytes(int,ReadOnlySpan<byte>)",
        "ReadBytes(Span<byte>)",
        "WriteBytes(ReadOnlySpan<byte>)",
        "GetBytes(int,ByteBuf,int,int)",
        "SetBytes(int,ByteBuf,int,int)",
        "ReadBytes(ByteBuf,int)",
        "WriteBytes(ByteBuf,int)",
        "GetBytes(int,Socket,int)",
        "GetBytesAsync(int,Socket,int,CancellationToken)",
        "SetBytes(int,Socket,int)",
        "SetBytesAsync(int,Socket,int,CancellationToken)",
        "ReadBytes(Socket,int)",
        "ReadBytesAsync(Socket,int,CancellationToken)",
        "WriteBytes(Socket,int)",
        "WriteBytesAsync(Socket,int,CancellationToken)",
        "GetBytes(int,SafeFileHandle,long,int)",
        "SetBytes(int,SafeFileHandle,long,int)",
        "ReadBytes(SafeFileHandle,long,int)",
        "WriteBytes(SafeFileHandle,long,int)",
        "GetBytesAsync(int,SafeFileHandle,long,int,CancellationToken)",
        "SetBytesAsync(int,SafeFileHandle,long,int,CancellationToken)",
        "ReadBytesAsync(SafeFileHandle,long,int,CancellationToken)",
        "WriteBytesAsync(SafeFileHandle,long,int,CancellationToken)",
        "AsReadOnlyMemory(int,int)",
        "AsReadOnlySpan(int,int)",
        "AsReadOnlySequence(int,int)",
        "GetBytes(int,Stream,int)",
        "SetBytes(int,Stream,int)",
        "ReadBytes(Stream,int)",
        "WriteBytes(Stream,int)",
        "GetBytesAsync(int,Stream,int,CancellationToken)",
        "SetBytesAsync(int,Stream,int,CancellationToken)",
        "ReadBytesAsync(Stream,int,CancellationToken)",
        "WriteBytesAsync(Stream,int,CancellationToken)",
        "GetBytes(int,ByteBuf)",
        "GetBytes(int,ByteBuf,int)",
        "SetBytes(int,ByteBuf)",
        "SetBytes(int,ByteBuf,int)",
        "ReadBytes(ByteBuf)",
        "ReadBytes(ByteBuf,int,int)",
        "WriteBytes(ByteBuf)",
        "WriteBytes(ByteBuf,int,int)",
        "AddComponent(ByteBuf,bool)",
        "AddComponent(int,ByteBuf,bool)",
        "RemoveComponent(int)",
        "RemoveComponents(int,int)",
        "Decompose(int,int)",
        "Consolidate()",
        "Consolidate(int,int)",
        "DiscardReadComponents()",
        "AddComponents(ByteBuf[])",
        "AddComponents(ByteBuf[],bool)",
        "AddComponents(int,ByteBuf[],bool)",
        "AddComponents(IEnumerable<ByteBuf>,bool)",
        "AddComponents(int,IEnumerable<ByteBuf>,bool)",
        "AddFlattenedComponents(ByteBuf,bool)",
        "GetEnumerator()",
    ];
    private static void Request(Context c, int operation)
    {
        switch (operation)
        {
            case 0:
                c.Buffer.AsMemory(3, 4);
                break;
            case 1:
                c.Buffer.AsSpan(3, 4);
                break;
            case 2:
                c.Buffer.GetByte(3);
                break;
            case 3:
                c.Buffer.GetBoolean(3);
                break;
            case 4:
                c.Buffer.SetByte(3, 305419896);
                break;
            case 5:
                c.Buffer.SetBoolean(3, true);
                break;
            case 6:
                c.Buffer.GetShort(3);
                break;
            case 7:
                c.Buffer.SetShort(3, 305419896);
                break;
            case 8:
                c.Buffer.GetShortLE(3);
                break;
            case 9:
                c.Buffer.SetShortLE(3, 305419896);
                break;
            case 10:
                c.Buffer.GetInt(3);
                break;
            case 11:
                c.Buffer.SetInt(3, 305419896);
                break;
            case 12:
                c.Buffer.GetIntLE(3);
                break;
            case 13:
                c.Buffer.SetIntLE(3, 305419896);
                break;
            case 14:
                c.Buffer.GetLong(3);
                break;
            case 15:
                c.Buffer.SetLong(3, 81985529216486895L);
                break;
            case 16:
                c.Buffer.GetLongLE(3);
                break;
            case 17:
                c.Buffer.SetLongLE(3, 81985529216486895L);
                break;
            case 18:
                c.Buffer.GetUnsignedMedium(3);
                break;
            case 19:
                c.Buffer.GetUnsignedMediumLE(3);
                break;
            case 20:
                c.Buffer.GetMedium(3);
                break;
            case 21:
                c.Buffer.GetMediumLE(3);
                break;
            case 22:
                c.Buffer.SetMedium(3, 305419896);
                break;
            case 23:
                c.Buffer.SetMediumLE(3, 305419896);
                break;
            case 24:
                c.Buffer.GetUnsignedShort(3);
                break;
            case 25:
                c.Buffer.GetUnsignedShortLE(3);
                break;
            case 26:
                c.Buffer.GetUnsignedInt(3);
                break;
            case 27:
                c.Buffer.GetUnsignedIntLE(3);
                break;
            case 28:
                c.Buffer.GetChar(3);
                break;
            case 29:
                c.Buffer.SetChar(3, '\u00E9');
                break;
            case 30:
                c.Buffer.GetFloat(3);
                break;
            case 31:
                c.Buffer.GetFloatLE(3);
                break;
            case 32:
                c.Buffer.GetDouble(3);
                break;
            case 33:
                c.Buffer.GetDoubleLE(3);
                break;
            case 34:
                c.Buffer.SetFloat(3, 1.25f);
                break;
            case 35:
                c.Buffer.SetFloatLE(3, 1.25f);
                break;
            case 36:
                c.Buffer.SetDouble(3, 1.25d);
                break;
            case 37:
                c.Buffer.SetDoubleLE(3, 1.25d);
                break;
            case 38:
                c.Buffer.ReadByte();
                break;
            case 39:
                c.Buffer.WriteByte(305419896);
                break;
            case 40:
                c.Buffer.ReadBoolean();
                break;
            case 41:
                c.Buffer.WriteBoolean(true);
                break;
            case 42:
                c.Buffer.ReadShort();
                break;
            case 43:
                c.Buffer.WriteShort(305419896);
                break;
            case 44:
                c.Buffer.ReadShortLE();
                break;
            case 45:
                c.Buffer.WriteShortLE(305419896);
                break;
            case 46:
                c.Buffer.ReadMedium();
                break;
            case 47:
                c.Buffer.WriteMedium(305419896);
                break;
            case 48:
                c.Buffer.ReadMediumLE();
                break;
            case 49:
                c.Buffer.WriteMediumLE(305419896);
                break;
            case 50:
                c.Buffer.ReadInt();
                break;
            case 51:
                c.Buffer.WriteInt(305419896);
                break;
            case 52:
                c.Buffer.ReadIntLE();
                break;
            case 53:
                c.Buffer.WriteIntLE(305419896);
                break;
            case 54:
                c.Buffer.ReadLong();
                break;
            case 55:
                c.Buffer.WriteLong(81985529216486895L);
                break;
            case 56:
                c.Buffer.ReadLongLE();
                break;
            case 57:
                c.Buffer.WriteLongLE(81985529216486895L);
                break;
            case 58:
                c.Buffer.ReadFloat();
                break;
            case 59:
                c.Buffer.WriteFloat(1.25f);
                break;
            case 60:
                c.Buffer.ReadFloatLE();
                break;
            case 61:
                c.Buffer.WriteFloatLE(1.25f);
                break;
            case 62:
                c.Buffer.ReadDouble();
                break;
            case 63:
                c.Buffer.WriteDouble(1.25d);
                break;
            case 64:
                c.Buffer.ReadDoubleLE();
                break;
            case 65:
                c.Buffer.WriteDoubleLE(1.25d);
                break;
            case 66:
                c.Buffer.ReadUnsignedShort();
                break;
            case 67:
                c.Buffer.ReadUnsignedShortLE();
                break;
            case 68:
                c.Buffer.ReadUnsignedInt();
                break;
            case 69:
                c.Buffer.ReadUnsignedIntLE();
                break;
            case 70:
                c.Buffer.ReadUnsignedMedium();
                break;
            case 71:
                c.Buffer.ReadUnsignedMediumLE();
                break;
            case 72:
                c.Buffer.ReadChar();
                break;
            case 73:
                c.Buffer.WriteChar('\u00E9');
                break;
            case 74:
                c.Buffer.SkipBytes(4);
                break;
            case 75:
                c.Buffer.GetBytes(3, c.Bytes.AsSpan(2, 4));
                break;
            case 76:
                c.Buffer.SetBytes(3, c.Bytes.AsSpan(2, 4));
                break;
            case 77:
                c.Buffer.ReadBytes(c.Bytes.AsSpan(2, 4));
                break;
            case 78:
                c.Buffer.WriteBytes(c.Bytes.AsSpan(2, 4));
                break;
            case 79:
                c.Buffer.GetBytes(3, c.Peer, 5, 4);
                break;
            case 80:
                c.Buffer.SetBytes(3, c.Peer, 2, 4);
                break;
            case 81:
                c.Buffer.ReadBytes(c.Peer, 4);
                break;
            case 82:
                c.Buffer.WriteBytes(c.Peer, 4);
                break;
            case 83:
                c.Buffer.GetBytes(3, c.Socket, 4);
                break;
            case 84:
                c.Buffer.GetBytesAsync(3, c.Socket, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 85:
                c.Buffer.SetBytes(3, c.Socket, 4);
                break;
            case 86:
                c.Buffer.SetBytesAsync(3, c.Socket, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 87:
                c.Buffer.ReadBytes(c.Socket, 4);
                break;
            case 88:
                c.Buffer.ReadBytesAsync(c.Socket, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 89:
                c.Buffer.WriteBytes(c.Socket, 4);
                break;
            case 90:
                c.Buffer.WriteBytesAsync(c.Socket, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 91:
                c.Buffer.GetBytes(3, c.File, 11L, 4);
                break;
            case 92:
                c.Buffer.SetBytes(3, c.File, 11L, 4);
                break;
            case 93:
                c.Buffer.ReadBytes(c.File, 11L, 4);
                break;
            case 94:
                c.Buffer.WriteBytes(c.File, 11L, 4);
                break;
            case 95:
                c.Buffer.GetBytesAsync(3, c.File, 11L, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 96:
                c.Buffer.SetBytesAsync(3, c.File, 11L, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 97:
                c.Buffer.ReadBytesAsync(c.File, 11L, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 98:
                c.Buffer.WriteBytesAsync(c.File, 11L, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 99:
                c.Buffer.AsReadOnlyMemory(3, 4);
                break;
            case 100:
                c.Buffer.AsReadOnlySpan(3, 4);
                break;
            case 101:
                c.Buffer.AsReadOnlySequence(3, 4);
                break;
            case 102:
                c.Buffer.GetBytes(3, c.Stream, 4);
                break;
            case 103:
                c.Buffer.SetBytes(3, c.Stream, 4);
                break;
            case 104:
                c.Buffer.ReadBytes(c.Stream, 4);
                break;
            case 105:
                c.Buffer.WriteBytes(c.Stream, 4);
                break;
            case 106:
                c.Buffer.GetBytesAsync(3, c.Stream, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 107:
                c.Buffer.SetBytesAsync(3, c.Stream, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 108:
                c.Buffer.ReadBytesAsync(c.Stream, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 109:
                c.Buffer.WriteBytesAsync(c.Stream, 4, c.Cancellation.Token).GetAwaiter().GetResult();
                break;
            case 110:
                c.Buffer.GetBytes(3, c.Peer);
                break;
            case 111:
                c.Buffer.GetBytes(3, c.Peer, 4);
                break;
            case 112:
                c.Buffer.SetBytes(3, c.Peer);
                break;
            case 113:
                c.Buffer.SetBytes(3, c.Peer, 4);
                break;
            case 114:
                c.Buffer.ReadBytes(c.Peer);
                break;
            case 115:
                c.Buffer.ReadBytes(c.Peer, 5, 4);
                break;
            case 116:
                c.Buffer.WriteBytes(c.Peer);
                break;
            case 117:
                c.Buffer.WriteBytes(c.Peer, 2, 4);
                break;
            case 118:
                c.Buffer.AddComponent(c.Peer, true);
                break;
            case 119:
                c.Buffer.AddComponent(1, c.Peer, true);
                break;
            case 120:
                c.Buffer.RemoveComponent(1);
                break;
            case 121:
                c.Buffer.RemoveComponents(1, 2);
                break;
            case 122:
                c.Buffer.Decompose(4, 4);
                break;
            case 123:
                c.Buffer.Consolidate();
                break;
            case 124:
                c.Buffer.Consolidate(1, 2);
                break;
            case 125:
                c.Buffer.DiscardReadComponents();
                break;
            case 126:
                c.Buffer.AddComponents(c.Batch);
                break;
            case 127:
                c.Buffer.AddComponents(c.Batch, true);
                break;
            case 128:
                c.Buffer.AddComponents(1, c.Batch, true);
                break;
            case 129:
                c.Buffer.AddComponents((IEnumerable<ByteBuf>)c.Batch, true);
                break;
            case 130:
                c.Buffer.AddComponents(1, (IEnumerable<ByteBuf>)c.Batch, true);
                break;
            case 131:
                c.Buffer.AddFlattenedComponents(c.Peer, true);
                break;
            case 132:
                c.Buffer.GetEnumerator();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private static CompositeByteBuf Wrap(CompositeByteBuf root, int form, Tracker tracker)
    {
        CompositeByteBuf result = form switch
        {
            0 => new WrappedCompositeByteBuf(root),
            1 => new SimpleLeakAwareCompositeByteBuf(root, tracker),
            2 => new WrappedCompositeByteBuf(new WrappedCompositeByteBuf(root)),
            3 => new SimpleLeakAwareCompositeByteBuf(new WrappedCompositeByteBuf(root), tracker),
            _ => new AdvancedLeakAwareCompositeByteBuf(root, tracker)
        };
        tracker.Expected = result.Unwrap();
        return result;
    }

    private static ByteBuf Data(IByteBufAllocator allocator, int count)
    {
        ByteBuf b = allocator.Buffer(count, Math.Max(count, 1));

        for (int i = 0; i < count; ++i)
        {
            b.WriteByte(i + 1);
        }

        return b;
    }
    private sealed class KernelProbe(IByteBufAllocator allocator, bool direct, ByteBuf[] components)
        : CompositeByteBuf(allocator, direct, 16, components)
    {
        internal readonly DispatchFailure Failure = new();
        internal readonly List<(string Method, int Index, int Width, bool Little)> Calls = [];
        public override byte GetByte(int index)
        {
            throw new InvalidOperationException("Public primitive trap");
        }

        private void Visit(string name, int index, int width, bool little)
        {
            Calls.Add((name, index, width, little));
            throw Failure;
        }

        internal override byte ReadByteCore(int index)
        {
            Visit("ReadByte", index, 1, false);
            return 0;
        }

        internal override void WriteByteCore(int index, int value)
        {
            Assert.Equal(17, value);
            Visit("WriteByte", index, 1, false);
        }

        internal override ulong ReadWord(int index, int width, bool little)
        {
            Visit("ReadWord", index, width, little);
            return 0;
        }

        internal override ByteBuf SetWord(int index, ulong value, int width, bool little)
        {
            Assert.Equal(17UL, value);
            Visit("SetWord", index, width, little);
            return this;
        }
    }
    public static IEnumerable<object[]> KernelCases()
    {
        foreach (bool direct in new[] { false, true })
        {
            for (int form = 0; form < 3; ++form)
            {
                for (int operation = 0; operation < 6; ++operation)
                {
                    yield return [direct, form, operation];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(KernelCases))]
    public void InternalPrimitivesKeepWrappedKernelsSeparateFromPublicOverrides(bool direct, int form, int operation)
    {
        var native = new NativeMemoryAllocator();
        var allocator = new UnpooledByteBufAllocator(direct, native);
        ByteBuf data = Data(allocator, 32);
        var root = new KernelProbe(allocator, direct, [data]);
        var tracker = new Tracker();
        CompositeByteBuf b = Wrap(root, form, tracker);

        try
        {
            void Request()
            {
                switch (operation)
                {
                    case 0:
                        b.ReadByteCore(3);
                        break;
                    case 1:
                        b.WriteByteCore(3, 17);
                        break;
                    case 2:
                        b.ReadWord(3, 8, false);
                        break;
                    case 3:
                        b.ReadWord(3, 8, true);
                        break;
                    case 4:
                        b.SetWord(3, 17, 4, false);
                        break;
                    default:
                        b.SetWord(3, 17, 4, true);
                        break;
                }
            }

            Assert.Same(root.Failure, Assert.Throws<DispatchFailure>(() => Request()));
            var call = Assert.Single(root.Calls);
            Assert.Equal(operation switch
            {
                0 => "ReadByte",
                1 => "WriteByte",
                2 or 3 => "ReadWord",
                _ => "SetWord"
            }, call.Method);
            Assert.Equal((3, operation < 2 ? 1 : operation < 4 ? 8 : 4, operation is 3 or 5), (call.Index, call.Width, call.Little));
            Assert.Equal((0, 32, 1), (root.ReaderIndex(), root.WriterIndex(), root.RefCnt()));
            Assert.Equal(4, data.GetByte(3));
            Assert.Equal(0, tracker.Records);
        }
        finally
        {
            b.Release();
            Assert.Equal(0, native.ReservedBytes);
        }

        Assert.Equal(form == 1 ? 1 : 0, tracker.Closes);
    }

    // A pending single-consumption CLR operation proves that forwarding preserves
    // the original completion/exception/token, rather than executing local I/O.
    private sealed class PendingResult : IValueTaskSource<int>
    {
        private ManualResetValueTaskSourceCore<int> _core = new() { RunContinuationsAsynchronously = true };
        internal int Consumptions, Continuations;
        internal ValueTask<int> Task => new(this, _core.Version);
        internal void Complete(int value)
        {
            _core.SetResult(value);
        }

        internal void Fail(Exception failure)
        {
            _core.SetException(failure);
        }

        public int GetResult(short token)
        {
            ++Consumptions;
            return _core.GetResult(token);
        }

        public ValueTaskSourceStatus GetStatus(short token)
        {
            return _core.GetStatus(token);
        }

        public void OnCompleted(Action<object> continuation, object state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            ++Continuations;
            _core.OnCompleted(continuation, state, token, flags);
        }
    }
    private sealed class PendingProbe(IByteBufAllocator allocator, bool direct, ByteBuf[] components)
        : CompositeByteBuf(allocator, direct, 16, components)
    {
        internal readonly PendingResult Result = new();
        internal readonly DispatchFailure Failure = new();
        internal string Method;
        internal object Peer;
        internal int Index, Length, Calls;
        internal long Position;
        internal CancellationToken Token;
        private ValueTask<int> Begin(string method, object peer, int index, long position, int length, CancellationToken token)
        {
            ++Calls;
            Method = method;
            Peer = peer;
            Index = index;
            Position = position;
            Length = length;
            Token = token;
            return Result.Task;
        }

        public override ValueTask<int> SetBytesAsync(int index, Stream source, int length, CancellationToken token = default)
        {
            return Begin("SetStream", source, index, 0, length, token);
        }

        public override ValueTask<int> WriteBytesAsync(Stream source, int length, CancellationToken token = default)
        {
            return Begin("WriteStream", source, WriterIndex(), 0, length, token);
        }

        public override ValueTask<int> GetBytesAsync(int index, Socket destination, int length, CancellationToken token = default)
        {
            return Begin("GetSocket", destination, index, 0, length, token);
        }

        public override ValueTask<int> ReadBytesAsync(Socket destination, int length, CancellationToken token = default)
        {
            return Begin("ReadSocket", destination, ReaderIndex(), 0, length, token);
        }

        public override ValueTask<int> SetBytesAsync(int index, SafeFileHandle source, long position, int length, CancellationToken token = default)
        {
            return Begin("SetFile", source, index, position, length, token);
        }

        public override ValueTask<int> WriteBytesAsync(SafeFileHandle source, long position, int length, CancellationToken token = default)
        {
            return Begin("WriteFile", source, WriterIndex(), position, length, token);
        }
    }
    public static IEnumerable<object[]> PendingCases()
    {
        foreach (bool direct in new[] { false, true })
        {
            for (int form = 0; form < 5; ++form)
            {
                for (int operation = 0; operation < 6; ++operation)
                {
                    for (int mode = 0; mode < 3; ++mode)
                    {
                        yield return [direct, form, operation, mode];
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(PendingCases))]
    public async Task AsyncForwardingPreservesSingleCompletionRelativeStateAndCancellation(bool direct, int form, int operation, int mode)
    {
        var native = new NativeMemoryAllocator();
        var allocator = new UnpooledByteBufAllocator(direct, native);
        var root = new PendingProbe(allocator, direct, [Data(allocator, 32)]);
        root.SetIndex(3, 10);
        var tracker = new Tracker();
        CompositeByteBuf b = Wrap(root, form, tracker);
        using var stream = new MemoryStream(new byte[64]);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var file = new SafeFileHandle(nint.Zero, false);
        using var cancellation = new CancellationTokenSource();

        if (mode == 2)
        {
            cancellation.Cancel();
        }

        try
        {
            CancellationToken token = cancellation.Token;
            ValueTask<int> pending = operation switch
            {
                0 => b.SetBytesAsync(5, stream, 4, token),
                1 => b.WriteBytesAsync(stream, 4, token),
                2 => b.GetBytesAsync(5, socket, 4, token),
                3 => b.ReadBytesAsync(socket, 4, token),
                4 => b.SetBytesAsync(5, file, 11, 4, token),
                _ => b.WriteBytesAsync(file, 11, 4, token)
            };
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, root.Calls);
            Assert.Equal(new[] { "SetStream", "WriteStream", "GetSocket", "ReadSocket", "SetFile", "WriteFile" }[operation], root.Method);
            Assert.Same(operation < 2 ? stream : operation < 4 ? (object)socket : file, root.Peer);
            Assert.Equal(operation is 1 or 5 ? 10 : operation == 3 ? 3 : 5, root.Index);
            Assert.Equal(operation >= 4 ? 11 : 0, root.Position);
            Assert.Equal(4, root.Length);
            Assert.Equal(token, root.Token);
            Task<int> task = pending.AsTask();
            Assert.False(task.IsCompleted);
            Assert.Equal((3, 10), (b.ReaderIndex(), b.WriterIndex()));

            if (mode == 0)
            {
                // The wrapped operation owns index publication. The wrapper must not advance twice.
                if (operation is 1 or 5)
                {
                    root.WriterIndex(root.WriterIndex() + 2);
                }

                if (operation == 3)
                {
                    root.ReaderIndex(root.ReaderIndex() + 2);
                }

                root.Result.Complete(2);
                Assert.Equal(2, await task);
            }
            else if (mode == 1)
            {
                root.Result.Fail(root.Failure);
                Assert.Same(root.Failure, await Assert.ThrowsAsync<DispatchFailure>(() => task));
            }
            else
            {
                root.Result.Fail(new OperationCanceledException(token));
                Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task)).CancellationToken);
            }

            Assert.Equal((mode == 0 && operation == 3 ? 5 : 3, mode == 0 && operation is 1 or 5 ? 12 : 10), (b.ReaderIndex(), b.WriterIndex()));
            Assert.Equal(1, root.Result.Consumptions);
            Assert.Equal(1, root.Result.Continuations);
            Assert.Equal(form == 4 ? 1 : 0, tracker.Records);
            Assert.Equal(0, tracker.Closes);
        }
        finally
        {
            b.Release();
            Assert.Equal(0, native.ReservedBytes);
        }

        Assert.Equal(form is 1 or 3 or 4 ? 1 : 0, tracker.Closes);
    }

    public static IEnumerable<object[]> NestedCases()
    {
        foreach (bool direct in new[] { false, true })
        {
            for (int form = 0; form < 3; ++form)
            {
                for (int operation = 0; operation < 10; ++operation)
                {
                    yield return [direct, form, operation];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(NestedCases))]
    public async Task OrdinaryOuterWrapperPreservesInnerAdvancedTrackerAndFluentOwner(bool direct, int form, int operation)
    {
        var native = new NativeMemoryAllocator();
        var allocator = new UnpooledByteBufAllocator(direct, native);
        var root = new CompositeByteBuf(allocator, direct, 16, Data(allocator, 8), Data(allocator, 24));
        root.SetIndex(3, 16);
        var innerTracker = new Tracker { Expected = root };
        var inner = new AdvancedLeakAwareCompositeByteBuf(root, innerTracker);
        var outerTracker = new Tracker();
        CompositeByteBuf b = Wrap(inner, form, outerTracker);
        using var stream = new MemoryStream(new byte[] { 41, 42, 43, 44 });

        try
        {
            switch (operation)
            {
                case 0:
                    Assert.Equal(4, b.GetByte(3));
                    break;
                case 1:
                    Assert.Same(b, b.SetIntLE(3, 0x01020304));
                    break;
                case 2:
                    byte[] bytes = new byte[4];
                    Assert.Same(b, b.GetBytes(3, bytes.AsSpan()));
                    Assert.Equal(new byte[] { 4, 5, 6, 7 }, bytes);
                    break;
                case 3:
                    Assert.Equal(4, b.ReadByte());
                    Assert.Equal(4, b.ReaderIndex());
                    break;
                case 4:
                    Assert.Same(b, b.WriteByte(17));
                    Assert.Equal(17, b.WriterIndex());
                    break;
                case 5:
                    Assert.Equal(new byte[] { 4, 5, 6, 7 }, b.AsReadOnlySequence(3, 4).ToArray());
                    break;
                case 6:
                    Assert.Equal(4, await b.SetBytesAsync(3, stream, 4, TestContext.Current.CancellationToken));
                    break;
                case 7:
                    Assert.Same(b, b.AddComponent(Data(allocator, 4), true));
                    Assert.Equal(36, b.Capacity());
                    break;
                case 8:
                    Assert.Same(b, b.Consolidate());
                    Assert.Equal(1, b.NumComponents());
                    break;
                default:
                    Assert.Same(b, b.RemoveComponent(0));
                    Assert.Equal(24, b.Capacity());
                    break;
            }

            Assert.Equal(1, innerTracker.Records);
            Assert.Equal(0, outerTracker.Records);
            Assert.Equal(0, innerTracker.Closes);
            Assert.Equal(0, outerTracker.Closes);
        }
        finally
        {
            b.Release();
            Assert.Equal(0, native.ReservedBytes);
        }

        Assert.Equal(1, innerTracker.Closes);
        Assert.Equal(form == 1 ? 1 : 0, outerTracker.Closes);
    }
}
