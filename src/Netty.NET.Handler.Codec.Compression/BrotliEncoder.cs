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
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using SystemBrotliEncoder = System.IO.Compression.BrotliEncoder;

namespace Netty.NET.Handler.Codec.Compression;

/**
 * Compress a {@link ByteBuf} with the Brotli compression.
 * <p>
 * See <a href="https://github.com/google/brotli">brotli</a>.
 */
[Sharable]
public sealed class BrotliEncoder : MessageToByteEncoder<ByteBuf>
{

    private static readonly AttributeKey<Writer> ATTR = AttributeKey<Writer>.ValueOf("BrotliEncoderWriter");

    private readonly BrotliOptions parameters;
    private readonly bool isSharable;
    private Writer writer;

    /**
     * Create a new {@link BrotliEncoder} Instance with {@link BrotliOptions#DEFAULT}
     * and {@link #isSharable()} set to {@code true}
     */
    public BrotliEncoder() : this(BrotliOptions.DEFAULT)
    {
    }

    /**
     * Create a new {@link BrotliEncoder} Instance
     *
     * @param brotliOptions {@link BrotliOptions} to use and
     *                      {@link #isSharable()} set to {@code true}
     */
    public BrotliEncoder(BrotliOptions brotliOptions) : this(brotliOptions, true)
    {
    }

    /**
     * <p>
     * Create a new {@link BrotliEncoder} Instance and specify
     * whether this instance will be shared with multiple pipelines or not.
     * </p>
     *
     * If {@link #isSharable()} is true then on {@link #handlerAdded(ChannelHandlerContext)} call,
     * a new {@link Writer} will create, and it will be mapped using {@link Channel#attr(AttributeKey)}
     * so {@link BrotliEncoder} can be shared with multiple pipelines. This works fine but there on every
     * {@link #encode(ChannelHandlerContext, ByteBuf, ByteBuf)} call, we have to get the {@link Writer} associated
     * with the appropriate channel. And this will add a overhead. So it is recommended to set {@link #isSharable()}
     * to {@code false} and create new {@link BrotliEncoder} instance for every pipeline.
     *
     * @param parameters {@link Encoder.Parameters} to use
     * @param isSharable Set to {@code true} if this instance is shared else set to {@code false}
     */
    public BrotliEncoder(BrotliOptions parameters, bool isSharable) : base(typeof(ByteBuf))
    {
        this.parameters = ObjectUtil.CheckNotNull(parameters, "Parameters");
        this.isSharable = isSharable;
    }

    public override void HandlerAdded(IChannelHandlerContext ctx)
    {
        Writer writer = new Writer(parameters, ctx);

        if (isSharable)
        {
            ctx.Channel().Attr(ATTR).Set(writer);
        }
        else
        {
            this.writer = writer;
        }

        base.HandlerAdded(ctx);
    }

    public override void HandlerRemoved(IChannelHandlerContext ctx)
    {
        Finish(ctx);
        base.HandlerRemoved(ctx);
    }

    protected override void Encode(IChannelHandlerContext ctx, ByteBuf msg, ByteBuf @out)
    {
        // NO-OP
    }

    protected override ByteBuf AllocateBuffer(IChannelHandlerContext ctx, ByteBuf msg, bool preferDirect)
    {
        if (!msg.IsReadable())
        {
            return Unpooled.EmptyBuffer;
        }

        Writer writer;

        if (isSharable)
        {
            writer = ctx.Channel().Attr(ATTR).Get();
        }
        else
        {
            writer = this.writer;
        }

        // If Writer is 'null' then Writer is not open.
        if (writer == null)
        {
            return Unpooled.EmptyBuffer;
        }
        else
        {
            writer.Encode(msg, preferDirect);
            return writer.writableBuffer;
        }
    }

    public override bool IsSharable()
    {
        return isSharable;
    }

    /**
     * Finish the encoding, close streams and write final {@link ByteBuf} to the channel.
     *
     * @param ctx {@link ChannelHandlerContext} which we want to close
     * @throws IOException If an error occurred during closure
     */
    public void Finish(IChannelHandlerContext ctx)
    {
        _ = FinishEncode(ctx);
    }

    private Task FinishEncode(IChannelHandlerContext ctx)
    {
        Writer writer;

        if (isSharable)
        {
            writer = ctx.Channel().Attr(ATTR).GetAndSet(null);
        }
        else
        {
            writer = this.writer;
        }

        if (writer != null)
        {
            writer.Close();
            this.writer = null;
            return writer.closeFuture.Task;
        }

        return Task.CompletedTask;
    }

    public override Task CloseAsync(IChannelHandlerContext ctx, CancellationToken cancellationToken)
    {
        Task f = FinishEncode(ctx);
        return EncoderUtil.CloseAfterFinishEncode(ctx, f, cancellationToken);
    }

    /**
     * {@link Writer} is the implementation of {@link WritableByteChannel} which encodes
     * Brotli data and stores it into {@link ByteBuf}.
     */
    // Keep the mutable BCL encoder in a writable field so each call updates the same encoder state.
    private sealed class Writer
    {

        internal ByteBuf writableBuffer;
        private SystemBrotliEncoder brotliEncoderChannel;
        private readonly byte[] outputBuffer = new byte[16384];
        private readonly IChannelHandlerContext ctx;
        internal readonly TaskCompletionSource closeFuture;
        private bool closeInitiated;
        private bool isClosed;

        internal Writer(BrotliOptions parameters, IChannelHandlerContext ctx)
        {
            brotliEncoderChannel = new SystemBrotliEncoder(parameters.quality, parameters.window);
            this.ctx = ctx;
            this.closeFuture = new TaskCompletionSource();
        }

        // Compression can buffer output. Flush drains the processed input without marking the final block.
        internal void Encode(ByteBuf msg, bool preferDirect)
        {
            try
            {
                Allocate(preferDirect);

                // Compress data and flush it into Buffer.
                //
                // As soon as we call flush, Encoder will be triggered to write encoded
                // data into WritableByteChannel.
                //
                // A race condition will not arise because one flush call to encoder will result
                // in only 1 call at `write(ByteBuffer)`.
                ReadOnlyMemory<byte> nioBuffer = CompressionUtil.SafeReadableNioBuffer(msg);
                int position = 0;
                OperationStatus status;

                do
                {
                    status = brotliEncoderChannel.Compress(nioBuffer.Span.Slice(position), outputBuffer,
                            out int bytesConsumed, out int bytesWritten, false);
                    position += bytesConsumed;
                    Write(outputBuffer.AsSpan(0, bytesWritten));
                } while (status == OperationStatus.DestinationTooSmall);

                if (status == OperationStatus.InvalidData)
                {
                    throw new IOException("encoding failed");
                }

                msg.SkipBytes(position);

                do
                {
                    status = brotliEncoderChannel.Flush(outputBuffer, out int bytesWritten);
                    Write(outputBuffer.AsSpan(0, bytesWritten));
                } while (status == OperationStatus.DestinationTooSmall);

                if (status == OperationStatus.InvalidData)
                {
                    throw new IOException("encoding failed");
                }
            }
            catch (Exception)
            {
                ReferenceCountUtil.Release(msg);
                throw;
            }
        }

        private void Allocate(bool preferDirect)
        {
            if (preferDirect)
            {
                writableBuffer = ctx.Alloc().IoBuffer();
            }
            else
            {
                writableBuffer = ctx.Alloc().Buffer();
            }
        }

        public int Write(ReadOnlySpan<byte> src)
        {
            if (!IsOpen())
            {
                throw new ClosedChannelException();
            }

            return writableBuffer.WriteBytes(src).ReadableBytes();
        }

        public bool IsOpen()
        {
            return !isClosed;
        }

        public void Close()
        {
            if (closeInitiated)
            {
                return;
            }

            closeInitiated = true;
            ctx.Executor().Execute(() =>
            {
                try
                {
                    Finish(closeFuture);
                }
                catch (IOException ex)
                {
                    closeFuture.SetException(new InvalidOperationException("Failed to finish encoding", ex));
                }
            });
        }

        // CLR: brotliEncoderChannel.close() is Compress(empty source, outputBuffer, ..., isFinalBlock: true), which
        // finalizes "the internal stream" (https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.brotliencoder.compress?view=net-10.0),
        // repeated while it returns DestinationTooSmall, followed by Dispose(), as brotli4j's close() runs
        // encode(FINISH) and then destroys the native encoder in a finally block (Encoder.java, see the class comment);
        // its destination.close() call reaches Writer.close(), which returns at once because closeInitiated is set.
        // promise.setFailure(ex) is SetException(ex), and ctx.writeAndFlush(writableBuffer, promise) copies the
        // outcome of WriteAndFlushAsync into the promise with TrySetFromTask, as EncoderUtil completes its promise.
        public void Finish(TaskCompletionSource promise)
        {
            if (!isClosed)
            {
                // Allocate a buffer and write last pending data.
                Allocate(true);

                try
                {
                    try
                    {
                        OperationStatus status;

                        do
                        {
                            status = brotliEncoderChannel.Compress(ReadOnlySpan<byte>.Empty, outputBuffer,
                                    out _, out int bytesWritten, true);
                            Write(outputBuffer.AsSpan(0, bytesWritten));
                        } while (status == OperationStatus.DestinationTooSmall);

                        if (status == OperationStatus.InvalidData)
                        {
                            throw new IOException("encoding failed");
                        }
                    }
                    finally
                    {
                        brotliEncoderChannel.Dispose();
                    }

                    isClosed = true;
                }
                catch (Exception ex)
                {
                    promise.SetException(ex);

                    // Since we have already allocated Buffer for close operation,
                    // we will release that buffer to prevent memory leak.
                    ReferenceCountUtil.Release(writableBuffer);
                    return;
                }

                _ = ctx.WriteAndFlushAsync(writableBuffer).ContinueWith(static (write, state) =>
                        ((TaskCompletionSource) state).TrySetFromTask(write), promise,
                        CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
