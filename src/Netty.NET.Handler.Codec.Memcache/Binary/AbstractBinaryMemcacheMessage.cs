/*
 * Copyright 2013 The Netty Project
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
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Codec.Memcache;

namespace Netty.NET.Handler.Codec.Memcache.Binary;

/**
 * Default implementation of a {@link BinaryMemcacheMessage}.
 */
[UnstableApi]
public abstract class AbstractBinaryMemcacheMessage
    : AbstractMemcacheObject, IBinaryMemcacheMessage
{

    /**
     * Contains the optional key.
     */
    private ByteBuf key;

    /**
     * Contains the optional extras.
     */
    private ByteBuf extras;

    private byte magic;
    private byte opcode;
    private short keyLength;
    private byte extrasLength;
    private byte dataType;
    private int totalBodyLength;
    private int opaque;
    private long cas;

    /**
     * Create a new instance with all properties set.
     *
     * @param key    the message key.
     * @param extras the message extras.
     */
    protected AbstractBinaryMemcacheMessage(ByteBuf key, ByteBuf extras)
    {
        keyLength = unchecked((short) CheckLength(key, ushort.MaxValue, nameof(key)));
        extrasLength = (byte) CheckLength(extras, byte.MaxValue, nameof(extras));
        this.key = key;
        this.extras = extras;
        totalBodyLength = (ushort) keyLength + extrasLength;
    }

    public ByteBuf Key()
    {
        return key;
    }

    public ByteBuf Extras()
    {
        return extras;
    }

    public IBinaryMemcacheMessage SetKey(ByteBuf key)
    {
        int newLength = CheckLength(key, ushort.MaxValue, nameof(key));
        if (this.key != null)
        {
            this.key.Release();
        }

        this.key = key;
        int oldLength = (ushort) keyLength;
        keyLength = unchecked((short) newLength);
        totalBodyLength += newLength - oldLength;
        return this;
    }

    public IBinaryMemcacheMessage SetExtras(ByteBuf extras)
    {
        int newLength = CheckLength(extras, byte.MaxValue, nameof(extras));
        if (this.extras != null)
        {
            this.extras.Release();
        }

        this.extras = extras;
        int oldLength = extrasLength;
        extrasLength = (byte) newLength;
        totalBodyLength += newLength - oldLength;
        return this;
    }

    private static int CheckLength(ByteBuf buffer, int maximum, string name)
    {
        int length = buffer?.ReadableBytes() ?? 0;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, maximum, name);
        return length;
    }

    public byte Magic()
    {
        return magic;
    }

    public IBinaryMemcacheMessage SetMagic(byte magic)
    {
        this.magic = magic;
        return this;
    }

    public long Cas()
    {
        return cas;
    }

    public IBinaryMemcacheMessage SetCas(long cas)
    {
        this.cas = cas;
        return this;
    }

    public int Opaque()
    {
        return opaque;
    }

    public IBinaryMemcacheMessage SetOpaque(int opaque)
    {
        this.opaque = opaque;
        return this;
    }

    public int TotalBodyLength()
    {
        return totalBodyLength;
    }

    public IBinaryMemcacheMessage SetTotalBodyLength(int totalBodyLength)
    {
        this.totalBodyLength = totalBodyLength;
        return this;
    }

    public byte DataType()
    {
        return dataType;
    }

    public IBinaryMemcacheMessage SetDataType(byte dataType)
    {
        this.dataType = dataType;
        return this;
    }

    public byte ExtrasLength()
    {
        return extrasLength;
    }

    /**
     * Set the extras length of the message.
     * <p/>
     * This may be 0, since the extras content is optional.
     *
     * @param extrasLength the extras length.
     */
    internal IBinaryMemcacheMessage SetExtrasLength(byte extrasLength)
    {
        this.extrasLength = extrasLength;
        return this;
    }

    public short KeyLength()
    {
        return keyLength;
    }

    /**
     * Set the key length of the message.
     * <p/>
     * This may be 0, since the key is optional.
     *
     * @param keyLength the key length to use.
     */
    internal IBinaryMemcacheMessage SetKeyLength(short keyLength)
    {
        this.keyLength = keyLength;
        return this;
    }

    public byte Opcode()
    {
        return opcode;
    }

    public IBinaryMemcacheMessage SetOpcode(byte opcode)
    {
        this.opcode = opcode;
        return this;
    }

    public override IBinaryMemcacheMessage Retain()
    {
        base.Retain();
        return this;
    }

    public override IBinaryMemcacheMessage Retain(int increment)
    {
        base.Retain(increment);
        return this;
    }

    protected override void Deallocate()
    {
        if (key != null)
        {
            key.Release();
        }

        if (extras != null)
        {
            extras.Release();
        }
    }

    public override IBinaryMemcacheMessage Touch()
    {
        base.Touch();
        return this;
    }

    public override IBinaryMemcacheMessage Touch(object hint)
    {
        if (key != null)
        {
            key.Touch(hint);
        }

        if (extras != null)
        {
            extras.Touch(hint);
        }

        return this;
    }

    /**
     * Copies special metadata hold by this instance to the provided instance
     *
     * @param dst The instance where to copy the metadata of this instance to
     */
    internal void CopyMeta(AbstractBinaryMemcacheMessage dst)
    {
        dst.magic = magic;
        dst.opcode = opcode;
        dst.keyLength = keyLength;
        dst.extrasLength = extrasLength;
        dst.dataType = dataType;
        dst.totalBodyLength = totalBodyLength;
        dst.opaque = opaque;
        dst.cas = cas;
    }
}
