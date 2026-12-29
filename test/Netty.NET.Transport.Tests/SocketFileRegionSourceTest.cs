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
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Buffer;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using static Netty.NET.Transport.Tests.TestsuitePermutation;

namespace Netty.NET.Transport.Tests;

#pragma warning disable xUnit1069 // The xUnit Timeout bounds the Runner body, which has no other cancellable wait.
#pragma warning disable xUnit1051 // The source waits for and closes its channels independently of the test cancellation.
public class SocketFileRegionSourceTest : AbstractSocketTest
{
    internal static readonly byte[] data = new byte[1048576 * 10];

    static SocketFileRegionSourceTest()
    {
        Random.Shared.NextBytes(data);
    }

    protected virtual bool Domain => false;

    protected override List<IBootstrapComboFactory<ServerBootstrap, Bootstrap>> NewFactories()
    {
        if (!Domain)
        {
            return base.NewFactories();
        }

        DomainSocketSourceTest.RequireDomainSockets();

        return DomainSocketTestPermutation.INSTANCE.DomainSocket();
    }

    protected override EndPoint NewSocketAddress()
    {
        return Domain ? DomainSocketTestPermutation.NewDomainSocketAddress() : base.NewSocketAddress();
    }

    [Fact]
    public async Task TestFileRegion()
    {
        await Run(TestContext.Current, TestFileRegion0);
    }

    protected virtual bool SupportsCustomFileRegion()
    {
        return true;
    }

    [Fact]
    public async Task TestCustomFileRegion()
    {
        Assert.SkipUnless(SupportsCustomFileRegion(), "assumption is not true");
        await Run(TestContext.Current, TestCustomFileRegion0);
    }

    [Fact(Timeout = 30000)]
    public async Task TestTwoCustomFileRegionsWithOneFlush()
    {
        Assert.SkipUnless(SupportsCustomFileRegion(), "assumption is not true");
        await Run(TestContext.Current, TestTwoCustomFileRegionsWithOneFlush0);
    }

    [Fact]
    public async Task TestFileRegionNotAutoRead()
    {
        await Run(TestContext.Current, TestFileRegionNotAutoRead0);
    }

    [Fact]
    public async Task TestFileRegionVoidPromise()
    {
        await Run(TestContext.Current, TestFileRegionVoidPromise0);
    }

    [Fact]
    public async Task TestFileRegionVoidPromiseNotAutoRead()
    {
        await Run(TestContext.Current, TestFileRegionVoidPromiseNotAutoRead0);
    }

    [Fact]
    public async Task TestFileRegionCountLargerThenFile()
    {
        await Run(TestContext.Current, TestFileRegionCountLargerThenFile0);
    }

    [Fact(Timeout = 30000)]
    public async Task TestFileRegionDrainStopsAtCompletion()
    {
        Assert.SkipUnless(SupportsCustomFileRegion(), "assumption is not true");
        await Run(TestContext.Current, TestFileRegionDrainStopsAtCompletion0);
    }

    private async Task TestFileRegion0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestFileRegion0(sb, cb, false, true, true);
    }

    private async Task TestCustomFileRegion0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestFileRegion0(sb, cb, false, true, false);
    }

    private static async Task TestTwoCustomFileRegionsWithOneFlush0(ServerBootstrap sb, Bootstrap cb)
    {
        const int firstLength = 512 * 1024;
        const int secondLength = 4 * 1024;
        byte[] payload = new byte[firstLength + secondLength];
        Random.Shared.NextBytes(payload);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var receiver = new TestHandler(true, payload);
        sb.ChildOption(ChannelOption.AUTO_READ, true).ChildHandler(receiver);
        cb.Option(ChannelOption.AUTO_READ, true).Handler(new DropHandler());

        string firstPath = null;
        string secondPath = null;
        IChannel server = null;
        IChannel client = null;

        try
        {
            firstPath = Path.GetTempFileName();
            secondPath = Path.GetTempFileName();
            File.WriteAllBytes(firstPath, payload.AsSpan(0, firstLength));
            File.WriteAllBytes(secondPath, payload.AsSpan(firstLength));

            server = await sb.BindAsync(cancellationToken);
            client = await cb.ConnectAsync(server.LocalAddress(), cancellationToken);
            var firstRegion = new FileRegionWrapper(new DefaultFileRegion(new FileInfo(firstPath), 0, firstLength));
            var secondRegion = new FileRegionWrapper(new DefaultFileRegion(new FileInfo(secondPath), 0, secondLength));

            Task firstWrite = client.WriteAsync(firstRegion, cancellationToken);
            Task secondWrite = client.WriteAndFlushAsync(secondRegion, cancellationToken);
            await Task.WhenAll(firstWrite, secondWrite).WaitAsync(cancellationToken);

            while (receiver.counter < payload.Length && Volatile.Read(ref receiver.exception) == null)
            {
                await Task.Delay(50, cancellationToken);
            }

            Assert.Null(Volatile.Read(ref receiver.exception));
            Assert.Equal(payload.Length, receiver.counter);
            Assert.True(secondRegion.TransferToCalls() >= 1);
        }
        finally
        {
            try
            {
                await Task.WhenAll(
                    client?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    receiver.channel?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask,
                    server?.CloseAsync(CancellationToken.None) ?? Task.CompletedTask);
            }
            finally
            {
                if (firstPath != null)
                {
                    File.Delete(firstPath);
                }

                if (secondPath != null)
                {
                    File.Delete(secondPath);
                }
            }
        }
    }

    private async Task TestFileRegionVoidPromise0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestFileRegion0(sb, cb, true, true, true);
    }

    private async Task TestFileRegionNotAutoRead0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestFileRegion0(sb, cb, false, false, true);
    }

    private async Task TestFileRegionVoidPromiseNotAutoRead0(ServerBootstrap sb, Bootstrap cb)
    {
        await TestFileRegion0(sb, cb, true, false, true);
    }

    private async Task TestFileRegionCountLargerThenFile0(ServerBootstrap sb, Bootstrap cb)
    {
        FileInfo file = PlatformDependent.CreateTempFile("netty-", ".tmp", null);
        DeleteOnExit(file);

        FileStream @out = new FileStream(file.FullName, FileMode.Create, FileAccess.Write);
        @out.Write(data);
        @out.Close();

        sb.ChildHandler(new DropHandler());
        cb.Handler(new ChannelInboundHandlerAdapter());

        IChannel sc = await sb.BindAsync();
        IChannel cc = await cb.ConnectAsync(sc.LocalAddress());

        // Request file region which is bigger then the underlying file.
        IFileRegion region = new DefaultFileRegion(
                OpenRead(file), 0, data.Length + 1024);

        // CLR: Future.await() waits without rethrowing; awaiting Task.WhenAny does the same because its Task "always
        // ends in the RanToCompletion state" (https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.whenany).
        // Task.Exception wraps the cause in an AggregateException, and Assert.IsAssignableFrom is assertInstanceOf.
        Task write = cc.WriteAndFlushAsync(region);
        await Task.WhenAny(write);
        Assert.IsAssignableFrom<IOException>(write.Exception?.InnerException);
        await cc.CloseAsync();
        await sc.CloseAsync();
    }

    /**
     * Reproducer for a {@code FileRegion} drain-loop overshoot. Transports must short-circuit
     * as soon as the region reports {@code transferred() >= count()}; any extra
     * {@code transferTo} call violates the contract and would corrupt
     * implementations that lazily emit per-chunk framing.
     *
     * <p>A custom {@link FileRegion} whose {@code transferTo} advances {@code transferred}
     * past the bytes it writes to the target on a single call (legal: an encryption- or
     * framing-on-write FileRegion that flushes a complete inner chunk in one call behaves
     * this way) records every {@code transferTo} invocation made past
     * {@code transferred == count}. The expected behaviour for every transport is that
     * {@code transferToCallsPastCompletion} stays zero.
     */
    private async Task TestFileRegionDrainStopsAtCompletion0(ServerBootstrap sb, Bootstrap cb)
    {
        // Region size > 1 so any chunked transport (e.g. io_uring's generic FileRegion fallback)
        // that sizes its chunk buffer from count() retains spare capacity after the first
        // (and only) source byte is written -- without that spare capacity an inner drain loop
        // would exit on writableBytes() == 0 and the overshoot path would not be exercised.
        const int regionSize = 16;

        sb.ChildHandler(new DrainHandler());
        cb.Handler(new ChannelInboundHandlerAdapter());

        IChannel sc = await sb.BindAsync();
        IChannel cc = await cb.ConnectAsync(sc.LocalAddress());

        try
        {
            // OioByteStreamChannel#doWriteFileRegion drains using a locally-tracked
            // bytes-written counter as the transferTo position (ignoring transferred()), so an
            // ill-behaved FileRegion that advances transferred() past actual bytes written --
            // the exact pattern this fixture uses to exercise the overshoot path -- cannot
            // satisfy OIO's loop without violating the position invariant. The overshoot
            // detection is meaningless on OIO for the same reason; skip the permutation.
            // CLR: OioSocketChannel is deprecated-not-ported and the harness adds no OIO permutation, so
            // assumeFalse(cc instanceof OioSocketChannel, "OIO transport does not honour transferred() for drain-loop
            // termination") always holds and has no CLR statement.

            OvershootDetectingFileRegion region = new OvershootDetectingFileRegion(regionSize);
            // sync() blocks until the write future completes, by which point every
            // transferTo() call the transport is going to make has already been made --
            // the fixture's call counter is observable here without any timing wait. Ref
            // ownership is transferred to the pipeline on writeAndFlush(), which releases
            // it as the write completes (success or failure).
            await cc.WriteAndFlushAsync(region);
            int overshoot = Volatile.Read(ref region.transferToCallsPastCompletion);
            Assert.True(0 == overshoot,
                    "transferTo() invoked " + overshoot
                            + " time(s) after region.transferred() reached region.count()="
                            + regionSize);
        }
        finally
        {
            await cc.CloseAsync();
            await sc.CloseAsync();
        }
    }

    private static async Task TestFileRegion0(
            ServerBootstrap sb, Bootstrap cb, bool voidPromise, bool autoRead, bool defaultFileRegion)
    {
        sb.ChildOption(ChannelOption.AUTO_READ, autoRead);
        cb.Option(ChannelOption.AUTO_READ, autoRead);

        const int bufferSize = 1024;
        FileInfo file = PlatformDependent.CreateTempFile("netty-", ".tmp", null);
        DeleteOnExit(file);

        FileStream @out = new FileStream(file.FullName, FileMode.Create, FileAccess.Write);
        Random random = Random.Shared;

        // Prepend random data which will not be transferred, so that we can test non-zero start offset
        int startOffset = random.Next(8192);

        for (int i = 0; i < startOffset; i ++)
        {
            @out.WriteByte((byte) random.Next());
        }

        // .. and here comes the real data to transfer.
        @out.Write(data, bufferSize, data.Length - bufferSize);

        // .. and then some extra data which is not supposed to be transferred.
        for (int i = random.Next(8192); i > 0; i --)
        {
            @out.WriteByte((byte) random.Next());
        }

        @out.Close();

        IChannelHandler ch = new TestClientHandler(autoRead);
        TestHandler sh = new TestHandler(autoRead);

        sb.ChildHandler(sh);
        cb.Handler(ch);

        IChannel sc = await sb.BindAsync();

        IChannel cc = await cb.ConnectAsync(sc.LocalAddress());
        IFileRegion region = new DefaultFileRegion(
                OpenRead(file), startOffset, data.Length - bufferSize);
        IFileRegion emptyRegion = new DefaultFileRegion(OpenRead(file), 0, 0);

        if (!defaultFileRegion)
        {
            region = new FileRegionWrapper(region);
            emptyRegion = new FileRegionWrapper(emptyRegion);
        }

        // Do write ByteBuf and then FileRegion to ensure that mixed writes work
        // Also, write an empty FileRegion to test if writing an empty FileRegion does not cause any issues.
        //
        // See https://github.com/netty/netty/issues/2769
        //     https://github.com/netty/netty/issues/2964
        if (voidPromise)
        {
            Assert.Same(cc.VoidPromise(), cc.Write(
                    RandomBufferType(cc.Alloc(), data, 0, bufferSize), cc.VoidPromise()));
            Assert.Same(cc.VoidPromise(), cc.Write(emptyRegion, cc.VoidPromise()));
            Assert.Same(cc.VoidPromise(), cc.WriteAndFlush(region, cc.VoidPromise()));
        }
        else
        {
            Task bufferWrite = cc.WriteAsync(RandomBufferType(cc.Alloc(), data, 0, bufferSize));
            Assert.NotNull(bufferWrite);
            Assert.NotSame(cc.VoidPromise(), bufferWrite);

            Task emptyWrite = cc.WriteAsync(emptyRegion);
            Assert.NotNull(emptyWrite);
            Assert.NotSame(cc.VoidPromise(), emptyWrite);

            Task regionWrite = cc.WriteAndFlushAsync(region);
            Assert.NotNull(regionWrite);
            Assert.NotSame(cc.VoidPromise(), regionWrite);
        }

        while (sh.counter < data.Length)
        {
            if (Volatile.Read(ref sh.exception) != null)
            {
                break;
            }

            await Task.Delay(50);
        }

        await sh.channel.CloseAsync();
        await cc.CloseAsync();
        await sc.CloseAsync();

        if (sh.exception != null && !(sh.exception is IOException))
        {
            throw sh.exception;
        }

        if (sh.exception != null)
        {
            throw sh.exception;
        }

        // Make sure we did not receive more than we expected.
        Assert.Equal(data.Length, sh.counter);
    }

    private static FileStream OpenRead(FileInfo file)
    {
        return new FileStream(file.FullName, FileMode.Open, FileAccess.Read);
    }

    // CLR: File.deleteOnExit() "Requests that the file or directory denoted by this abstract pathname be deleted when
    // the virtual machine terminates" (https://docs.oracle.com/en/java/javase/21/docs/api/java.base/java/io/File.html);
    // the BCL has no such method, so an AppDomain.ProcessExit handler, which "can perform termination activities, such
    // as closing files" (https://learn.microsoft.com/en-us/dotnet/api/system.appdomain.processexit), deletes the file
    // when the test host exits. Like deleteOnExit, a failed deletion is ignored.
    private static void DeleteOnExit(FileInfo file)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                file.Delete();
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        };
    }

    protected sealed class DropHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            // Just drop the message.
        }
    }

    private sealed class DrainHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf msg)
        {
            // drain
        }
    }

    private sealed class TestClientHandler(bool autoRead) : SimpleChannelInboundHandler<object>
    {
        protected override void ChannelRead0(IChannelHandlerContext ctx, object msg)
        {
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            if (!autoRead)
            {
                ctx.Read();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
        {
            _ = ctx.CloseAsync();
        }
    }

    private class TestHandler : SimpleChannelInboundHandler<ByteBuf>
    {
        private readonly bool autoRead;
        private readonly byte[] expected;
        internal volatile IChannel channel;
        internal Exception exception;
        internal volatile int counter;

        internal TestHandler(bool autoRead) : this(autoRead, data)
        {
        }

        internal TestHandler(bool autoRead, byte[] expected)
        {
            this.autoRead = autoRead;
            this.expected = expected;
        }

        public override void ChannelActive(IChannelHandlerContext ctx)
        {
            channel = ctx.Channel();

            if (!autoRead)
            {
                ctx.Read();
            }
        }

        protected override void ChannelRead0(IChannelHandlerContext ctx, ByteBuf @in)
        {
            byte[] actual = new byte[@in.ReadableBytes()];
            @in.ReadBytes(actual);

            int lastIdx = counter;

            for (int i = 0; i < actual.Length; i ++)
            {
                Assert.Equal(expected[i + lastIdx], actual[i]);
            }

            counter += actual.Length;
        }

        public override void ChannelReadComplete(IChannelHandlerContext ctx)
        {
            if (!autoRead)
            {
                ctx.Read();
            }
        }

        public override void ExceptionCaught(IChannelHandlerContext ctx,
                Exception cause)
        {
            if (Interlocked.CompareExchange(ref exception, cause, null) == null)
            {
                _ = ctx.CloseAsync();
            }
        }
    }

    /**
     * Custom {@link FileRegion} that advances {@code transferred()} past the bytes it writes
     * to the target on a single {@code transferTo} call -- the same pattern an
     * encryption-on-write or framing FileRegion follows when it reports an inner chunk as
     * "delivered" once that chunk fully drains. Records every {@code transferTo} invocation
     * made after the region has been fully transferred so a drain-loop overshoot is visible
     * synchronously on the writer side.
     *
     * <ul>
     *   <li>{@link #count()} returns the constant configured size.</li>
     *   <li>The first {@code transferTo} call writes one byte to the target; once that
     *       byte is accepted it advances {@code transferred} to {@code count} and returns
     *       the bytes written.</li>
     *   <li>Every subsequent {@code transferTo} call increments
     *       {@link #transferToCallsPastCompletion} and writes one phantom byte to mimic
     *       the protocol-corrupting side effect a real overshoot would produce.</li>
     * </ul>
     * The {@code transferred} field is written and read only on the EventLoop (in
     * {@code transferTo} and the surrounding drain loop), so no synchronization is needed.
     * The cross-thread observation channel is the {@link AtomicInteger} counter, which the
     * test reads after {@code writeAndFlush(...).sync()} establishes the happens-before.
     */
    private sealed class OvershootDetectingFileRegion : AbstractReferenceCounted, IFileRegion
    {
        private readonly long count;
        private long transferred;
        internal int transferToCallsPastCompletion;

        internal OvershootDetectingFileRegion(long count)
        {
            // count must be > 1 so the chunk buffer retains writable capacity after the first
            // source byte is written -- otherwise the drain-loop overshoot path is not exercised.
            this.count = ObjectUtil.CheckInRange(count, 2L, long.MaxValue, "count");
        }

        public long Position()
        {
            return 0;
        }

        public long Count()
        {
            return count;
        }

        public long Transferred()
        {
            return transferred;
        }

        public long TransferTo(Stream target, long position)
        {
            // Per FileRegion's contract, the caller passes transferred() as position. Surface
            // a violation via IOException so the transport's catch (Exception) at the write
            // site routes it to the write future's cause -- a JUnit AssertionError would
            // bypass that catch and wedge the EventLoop.
            if (position != transferred)
            {
                throw new IOException("transferTo position " + position + " != transferred() "
                        + transferred);
            }

            if (transferred < count)
            {
                target.WriteByte(0x42);
                transferred = count;
                return 1;
            }

            Interlocked.Increment(ref transferToCallsPastCompletion);
            target.WriteByte(0xFF);
            return 1;
        }

        protected override void Deallocate()
        {
            // No native resources to release. The overshoot counter is observed on the
            // writer thread immediately after sync() returns; nothing else needs cleanup.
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

    protected sealed class FileRegionWrapper : IFileRegion
    {
        private readonly IFileRegion region;
        private int _transferToCalls;

        internal FileRegionWrapper(IFileRegion region)
        {
            this.region = region;
        }

        public int RefCnt()
        {
            return region.RefCnt();
        }

        public long Position()
        {
            return region.Position();
        }

        public bool Release()
        {
            return region.Release();
        }

        public long Transferred()
        {
            return region.Transferred();
        }

        public long Count()
        {
            return region.Count();
        }

        public bool Release(int decrement)
        {
            return region.Release(decrement);
        }

        public long TransferTo(Stream target, long position)
        {
            Interlocked.Increment(ref _transferToCalls);
            return region.TransferTo(target, position);
        }

        internal int TransferToCalls()
        {
            return Volatile.Read(ref _transferToCalls);
        }

        public IFileRegion Retain()
        {
            region.Retain();
            return this;
        }

        public IFileRegion Retain(int increment)
        {
            region.Retain(increment);
            return this;
        }

        public IFileRegion Touch()
        {
            region.Touch();
            return this;
        }

        public IFileRegion Touch(object hint)
        {
            region.Touch(hint);
            return this;
        }

        IReferenceCounted IReferenceCounted.Retain()
        {
            return Retain();
        }

        IReferenceCounted IReferenceCounted.Retain(int increment)
        {
            return Retain(increment);
        }

        IReferenceCounted IReferenceCounted.Touch()
        {
            return Touch();
        }

        IReferenceCounted IReferenceCounted.Touch(object hint)
        {
            return Touch(hint);
        }
    }
}
#pragma warning restore xUnit1051
#pragma warning restore xUnit1069
