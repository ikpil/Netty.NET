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

using System.Net.Sockets;
using Netty.NET.Buffer;

namespace Netty.NET.Transport.Channels.Sockets;

/**
 * The message container that is used for {@link DomainDatagramChannel} to communicate with the remote peer.
 */
public sealed class DomainDatagramPacket : DefaultAddressedEnvelope<ByteBuf, UnixDomainSocketEndPoint>, IByteBufHolder
{
    /**
     * Create a new instance with the specified packet {@code data} and {@code recipient} address.
     */
    public DomainDatagramPacket(ByteBuf data, UnixDomainSocketEndPoint recipient) : base(data, recipient)
    {
    }

    /**
     * Create a new instance with the specified packet {@code data}, {@code recipient} address, and {@code sender}
     * address.
     */
    public DomainDatagramPacket(ByteBuf data, UnixDomainSocketEndPoint recipient, UnixDomainSocketEndPoint sender) : base(data, recipient, sender)
    {
    }

    public DomainDatagramPacket Copy()
    {
        return Replace(Content().Copy());
    }

    public DomainDatagramPacket Duplicate()
    {
        return Replace(Content().Duplicate());
    }

    public DomainDatagramPacket RetainedDuplicate()
    {
        return Replace(Content().RetainedDuplicate());
    }

    public DomainDatagramPacket Replace(ByteBuf content)
    {
        return new DomainDatagramPacket(content, Recipient(), Sender());
    }

    public new DomainDatagramPacket Retain()
    {
        base.Retain();
        return this;
    }

    public new DomainDatagramPacket Retain(int increment)
    {
        base.Retain(increment);
        return this;
    }

    public new DomainDatagramPacket Touch()
    {
        base.Touch();
        return this;
    }

    public new DomainDatagramPacket Touch(object hint)
    {
        base.Touch(hint);
        return this;
    }

    IByteBufHolder IByteBufHolder.Copy()
    {
        return Copy();
    }

    IByteBufHolder IByteBufHolder.Duplicate()
    {
        return Duplicate();
    }

    IByteBufHolder IByteBufHolder.RetainedDuplicate()
    {
        return RetainedDuplicate();
    }

    IByteBufHolder IByteBufHolder.Replace(ByteBuf content)
    {
        return Replace(content);
    }

    IByteBufHolder IByteBufHolder.Retain()
    {
        return Retain();
    }

    IByteBufHolder IByteBufHolder.Retain(int increment)
    {
        return Retain(increment);
    }

    IByteBufHolder IByteBufHolder.Touch()
    {
        return Touch();
    }

    IByteBufHolder IByteBufHolder.Touch(object hint)
    {
        return Touch(hint);
    }
}
