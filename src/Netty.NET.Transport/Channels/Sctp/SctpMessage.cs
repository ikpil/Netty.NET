/*
 * Copyright 2011 The Netty Project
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
using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Sctp;

/// <summary>Representation of an SCTP data chunk.</summary>
public sealed class SctpMessage : DefaultByteBufHolder
{
    private readonly int _streamIdentifier;
    private readonly int _protocolIdentifier;
    private readonly bool _unordered;
    private readonly IMessageInfo _msgInfo;

    public SctpMessage(int protocolIdentifier, int streamIdentifier, ByteBuf payloadBuffer)
        : this(protocolIdentifier, streamIdentifier, false, payloadBuffer)
    {
    }

    public SctpMessage(int protocolIdentifier, int streamIdentifier, bool unordered, ByteBuf payloadBuffer)
        : base(payloadBuffer)
    {
        _protocolIdentifier = protocolIdentifier;
        _streamIdentifier = streamIdentifier;
        _unordered = unordered;
    }

    public SctpMessage(IMessageInfo msgInfo, ByteBuf payloadBuffer)
        : base(payloadBuffer)
    {
        ArgumentNullException.ThrowIfNull(msgInfo);

        _msgInfo = msgInfo;
        _streamIdentifier = msgInfo.StreamNumber();
        _protocolIdentifier = msgInfo.PayloadProtocolID();
        _unordered = msgInfo.IsUnordered();
    }

    public int StreamIdentifier()
    {
        return _streamIdentifier;
    }

    public int ProtocolIdentifier()
    {
        return _protocolIdentifier;
    }

    public bool IsUnordered()
    {
        return _unordered;
    }

    /// <summary>Returns the inbound message information or null for outbound messages.</summary>
    public IMessageInfo MessageInfo()
    {
        return _msgInfo;
    }

    public bool IsComplete()
    {
        if (_msgInfo != null)
        {
            return _msgInfo.IsComplete();
        }

        // All outbound SCTP messages are complete.
        return true;
    }

    public override bool Equals(object obj)
    {
        if (ReferenceEquals(this, obj))
        {
            return true;
        }

        if (obj is not SctpMessage sctpFrame)
        {
            return false;
        }

        if (_protocolIdentifier != sctpFrame._protocolIdentifier)
        {
            return false;
        }

        if (_streamIdentifier != sctpFrame._streamIdentifier)
        {
            return false;
        }

        if (_unordered != sctpFrame._unordered)
        {
            return false;
        }

        return Content().Equals(sctpFrame.Content());
    }

    public override int GetHashCode()
    {
        int result = _streamIdentifier;
        result = 31 * result + _protocolIdentifier;
        // Boolean.hashCode() uses 1231 and 1237.
        result = 31 * result + (_unordered ? 1231 : 1237);
        result = 31 * result + Content().GetHashCode();
        return result;
    }

    public override SctpMessage Copy()
    {
        return (SctpMessage)base.Copy();
    }

    public override SctpMessage Duplicate()
    {
        return (SctpMessage)base.Duplicate();
    }

    public override SctpMessage RetainedDuplicate()
    {
        return (SctpMessage)base.RetainedDuplicate();
    }

    public override SctpMessage Replace(ByteBuf content)
    {
        if (_msgInfo == null)
        {
            return new SctpMessage(_protocolIdentifier, _streamIdentifier, _unordered, content);
        }

        return new SctpMessage(_msgInfo, content);
    }

    public override SctpMessage Retain()
    {
        base.Retain();
        return this;
    }

    public override SctpMessage Retain(int increment)
    {
        base.Retain(increment);
        return this;
    }

    public override SctpMessage Touch()
    {
        base.Touch();
        return this;
    }

    public override SctpMessage Touch(object hint)
    {
        base.Touch(hint);
        return this;
    }

    public override string ToString()
    {
        return "SctpFrame{streamIdentifier=" + _streamIdentifier + ", protocolIdentifier=" + _protocolIdentifier +
               ", unordered=" + (_unordered ? "true" : "false") + ", data=" + ContentToString() + '}';
    }
}
