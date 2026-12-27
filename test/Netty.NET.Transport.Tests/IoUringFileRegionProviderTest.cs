/*
 * Copyright 2026 The Netty Project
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
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringFileRegionProviderTest
{
    private const int POSITION = 37;

    [Fact(Timeout = 60000)]
    public Task TestFileChannelUsesSplice()
    {
        return TestFileRegion(false, Native.IORING_OP_SPLICE, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 60000)]
    public Task TestLazyFileRegionUsesSplice()
    {
        return TestFileRegion(true, Native.IORING_OP_SPLICE, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 60000)]
    public Task TestZipFileChannelUsesSend()
    {
        return TestFileRegion(false, Native.IORING_OP_SEND, TestContext.Current.CancellationToken);
    }

    private static async Task TestFileRegion(bool lazy, byte expectedOpcode, CancellationToken token)
    {
        Assert.SkipUnless(IoUring.IsAvailable(), IoUring.UnavailabilityCause()?.ToString() ?? "io_uring unavailable.");
        Assert.SkipUnless(IoUring.IsSpliceSupported(), "SPLICE unavailable.");
        byte[] data = new byte[256 * 1024 + 73];
        new Random(0).NextBytes(data);
        byte[] expected = data[POSITION..^19];
        string path = Path.GetTempFileName();
        var recorder = new CompletionRecorder();
        var group = new MultiThreadIoEventLoopGroup(1, recorder);
        var handler = new Receiver(expected.Length);
        IChannel server = null;
        IChannel client = null;
        IChannel child = null;
        try
        {
            bool zip = expectedOpcode == Native.IORING_OP_SEND;
            if (zip)
            {
                using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
                using var entry = archive.CreateEntry("file").Open();
                entry.Write(data);
            }
            else
            {
                File.WriteAllBytes(path, data);
            }

            server = await new ServerBootstrap().Group(group).Channel<IoUringServerSocketChannel>()
                    .ChildHandler(handler).BindAsync(NetUtil.LOCALHOST4, 0, token);
            client = await new Bootstrap().Group(group).Channel<IoUringSocketChannel>()
                    .Handler(new ChannelInboundHandlerAdapter()).ConnectAsync(server.LocalAddress(), token);
            child = await handler.Accepted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);

            IFileRegion region = zip ? new ZipFileRegion(path, expected.Length) :
                    lazy ? new DefaultFileRegion(new FileInfo(path), POSITION, expected.Length) :
                    new DefaultFileRegion(File.OpenRead(path), POSITION, expected.Length);
            Task write = client.WriteAsync(region);
            if (lazy)
            {
                await client.EventLoop().SubmitAsync(() => Assert.False(((DefaultFileRegion)region).IsOpen()), token);
            }

            client.Flush();
            await write.WaitAsync(token);

            Assert.Equal(expected, await handler.Received.Task.WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.NotEmpty(recorder.Opcodes);
            Assert.All(recorder.Opcodes, opcode => Assert.Equal(expectedOpcode, opcode));
            Assert.Equal(0, region.RefCnt());
        }
        finally
        {
            if (client != null)
            {
                await client.CloseAsync();
            }

            if (child != null)
            {
                await child.CloseAsync();
            }

            if (server != null)
            {
                await server.CloseAsync();
            }

            await group.ShutdownGracefullyAsync();
            File.Delete(path);
        }
    }

    private sealed class Receiver(int length) : ChannelInboundHandlerAdapter
    {
        internal readonly TaskCompletionSource<IChannel> Accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<byte[]> Received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly byte[] _data = new byte[length];
        private int _offset;

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            Accepted.SetResult(ctx.Channel());
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            Received.TrySetException(cause);
            _ = ctx.CloseAsync();
        }

        public override void ChannelRead(IChannelHandlerContext ctx, object msg)
        {
            var buffer = (ByteBuf)msg;
            try
            {
                int size = buffer.ReadableBytes();
                buffer.ReadBytes(_data.AsSpan(_offset, size));
                _offset += size;
                if (_offset == length)
                {
                    Received.SetResult(_data);
                }
            }
            finally
            {
                buffer.Release();
            }
        }
    }

    // ZipArchiveEntry exposes a stream without a native file descriptor on .NET.
    private sealed class ZipFileRegion : AbstractReferenceCounted, IFileRegion
    {
        private readonly ZipArchive _archive;
        private readonly Stream _entry;
        private readonly int _count;
        private readonly byte[] _chunk = new byte[8192];
        private long _transferred;

        internal ZipFileRegion(string path, int count)
        {
            _archive = ZipFile.OpenRead(path);
            _entry = _archive.GetEntry("file").Open();
            _entry.ReadExactly(_chunk, 0, POSITION);
            _count = count;
        }

        public long Position()
        {
            return POSITION;
        }

        public long Count()
        {
            return _count;
        }

        public long Transferred()
        {
            return _transferred;
        }

        public long TransferTo(Stream target, long position)
        {
            Assert.Equal(_transferred, position);
            int read = _entry.Read(_chunk, 0, (int)Math.Min(_chunk.Length, _count - position));
            target.Write(_chunk, 0, read);
            _transferred += read;
            return read;
        }

        protected override void Deallocate()
        {
            _entry.Dispose();
            _archive.Dispose();
        }

        public new IFileRegion Retain()
        {
            base.Retain();
            return this;
        }

        public override IFileRegion Retain(int increment)
        {
            base.Retain(increment);
            return this;
        }

        public new IFileRegion Touch()
        {
            return this;
        }

        public override IFileRegion Touch(object hint)
        {
            return this;
        }
    }

    private sealed class CompletionRecorder : IIoHandlerFactory
    {
        internal readonly ConcurrentQueue<byte> Opcodes = new();

        public IIoHandler NewHandler(IThreadAwareExecutor executor)
        {
            return new RecordingIoUringIoHandler(this, IoUringIoHandler.NewFactory().NewHandler(executor));
        }
    }

    private sealed class RecordingIoUringIoHandler(CompletionRecorder recorder, IIoHandler inner) : IIoHandler
    {
        public void Initialize()
        {
            inner.Initialize();
        }

        public int Run(IIoHandlerContext context)
        {
            return inner.Run(context);
        }

        public void Wakeup()
        {
            inner.Wakeup();
        }

        public void PrepareToDestroy()
        {
            inner.PrepareToDestroy();
        }

        public void Destroy()
        {
            inner.Destroy();
        }

        public bool IsCompatible(Type type)
        {
            return inner.IsCompatible(type);
        }

        public IIoRegistration Register(IIoHandle handle)
        {
            return inner.Register(new RecordingHandle(recorder, handle));
        }
    }

    private sealed class RecordingHandle(CompletionRecorder recorder, IIoHandle inner) : IIoUringIoHandle
    {
        public void Handle(IIoRegistration registration, IIoEvent ioEvent)
        {
            byte opcode = ((IoUringIoEvent)ioEvent).Opcode();
            if (opcode is Native.IORING_OP_SPLICE or Native.IORING_OP_SEND or Native.IORING_OP_SEND_ZC or
                Native.IORING_OP_WRITE or Native.IORING_OP_WRITEV)
            {
                recorder.Opcodes.Enqueue(opcode);
            }

            inner.Handle(registration, ioEvent);
        }

        public void Registered()
        {
            inner.Registered();
        }

        public void Unregistered()
        {
            inner.Unregistered();
        }

        public void Close()
        {
            inner.Close();
        }
    }
}
