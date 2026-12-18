/*
 * Copyright 2012 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Collections.Generic;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sctp;

namespace Netty.NET.Handler.Codec.Sctp;

/// <summary>Reassembles fragmented SCTP messages so only complete messages reach the next handler.</summary>
public class SctpMessageCompletionHandler : MessageToMessageDecoder<SctpMessage>
{
    private const int DefaultMaxBufferedBytes = 16 * 1024 * 1024;

    private readonly Dictionary<int, List<ByteBuf>> _incompleteSctpMessages = new();
    private readonly int _maxIncompleteSctpMessages;
    private readonly int _maxFragments;
    private readonly int _maxBufferedBytes;
    private long _bufferedBytes;

    public SctpMessageCompletionHandler()
        : this(128, 128)
    {
    }

    public SctpMessageCompletionHandler(int maxIncompleteSctpMessages, int maxFragments)
        : this(maxIncompleteSctpMessages, maxFragments, DefaultMaxBufferedBytes)
    {
    }

    /// <param name="maxIncompleteSctpMessages">Maximum number of incomplete messages in flight.</param>
    /// <param name="maxFragments">Maximum number of fragments per message.</param>
    /// <param name="maxBufferedBytes">Maximum bytes buffered across all incomplete messages.</param>
    public SctpMessageCompletionHandler(int maxIncompleteSctpMessages, int maxFragments, int maxBufferedBytes)
        : base(typeof(SctpMessage))
    {
        _maxIncompleteSctpMessages = ObjectUtil.CheckPositive(maxIncompleteSctpMessages, nameof(maxIncompleteSctpMessages));
        _maxFragments = ObjectUtil.CheckPositive(maxFragments, nameof(maxFragments));
        _maxBufferedBytes = ObjectUtil.CheckPositive(maxBufferedBytes, nameof(maxBufferedBytes));
    }

    protected override void Decode(IChannelHandlerContext ctx, SctpMessage msg, IList<object> @out)
    {
        ByteBuf byteBuf = msg.Content();
        int protocolIdentifier = msg.ProtocolIdentifier();
        int streamIdentifier = msg.StreamIdentifier();
        bool isComplete = msg.IsComplete();
        bool isUnordered = msg.IsUnordered();

        if (!_incompleteSctpMessages.TryGetValue(streamIdentifier, out List<ByteBuf> frag))
        {
            // No previous fragments.
            if (isComplete)
            {
                @out.Add(msg.Retain());
            }
            else
            {
                if (_maxIncompleteSctpMessages <= _incompleteSctpMessages.Count)
                {
                    throw new CodecException("Too many incomplete sctp messages in flight: " + _maxIncompleteSctpMessages);
                }

                CheckBufferedBytes(byteBuf);

                frag = new List<ByteBuf>();
                frag.Add(byteBuf.Retain());
                _bufferedBytes += byteBuf.ReadableBytes();
                _incompleteSctpMessages.Add(streamIdentifier, frag);
            }
        }
        else
        {
            if (_maxFragments <= frag.Count)
            {
                throw new CodecException("Too many fragments for sctp message: " + _maxFragments);
            }

            CheckBufferedBytes(byteBuf);
            frag.Add(byteBuf.Retain());
            _bufferedBytes += byteBuf.ReadableBytes();

            if (isComplete)
            {
                _incompleteSctpMessages.Remove(streamIdentifier);
                CompositeByteBuf composite = ctx.Alloc().CompositeBuffer();

                for (int i = 0; i < frag.Count; i++)
                {
                    composite.AddComponent(frag[i], increaseWriterIndex: true);
                }

                SctpMessage assembledMsg = new SctpMessage(protocolIdentifier, streamIdentifier, isUnordered, composite);
                @out.Add(assembledMsg);
                RemoveBufferedBytes(frag);
            }
        }
    }

    private void CheckBufferedBytes(ByteBuf byteBuf)
    {
        int readableBytes = byteBuf.ReadableBytes();

        if (readableBytes > _maxBufferedBytes - _bufferedBytes)
        {
            throw new CodecException("Too many buffered bytes for incomplete sctp messages: " + _maxBufferedBytes);
        }
    }

    private void RemoveBufferedBytes(List<ByteBuf> buffers)
    {
        foreach (ByteBuf buffer in buffers)
        {
            _bufferedBytes -= buffer.ReadableBytes();
        }
    }

    public override void HandlerRemoved(IChannelHandlerContext ctx)
    {
        foreach (List<ByteBuf> buffers in _incompleteSctpMessages.Values)
        {
            foreach (ByteBuf buffer in buffers)
            {
                buffer.Release();
            }
        }

        _incompleteSctpMessages.Clear();
        _bufferedBytes = 0;
        base.HandlerRemoved(ctx);
    }

    public override void ExceptionCaught(IChannelHandlerContext ctx, Exception cause)
    {
        base.ExceptionCaught(ctx, cause);
        _ = ctx.CloseAsync();
    }
}
