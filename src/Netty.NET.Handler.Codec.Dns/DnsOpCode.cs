/*
 * Copyright 2015 The Netty Project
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
using System.Globalization;
using static Netty.NET.Common.Internal.ObjectUtil;

namespace Netty.NET.Handler.Codec.Dns;

/**
 * The DNS {@code OpCode} as defined in <a href="https://tools.ietf.org/html/rfc2929">RFC2929</a>.
 */
public class DnsOpCode : IComparable<DnsOpCode>
{

    /**
     * The 'Query' DNS OpCode, as defined in <a href="https://tools.ietf.org/html/rfc1035">RFC1035</a>.
     */
    public static readonly DnsOpCode QUERY = new DnsOpCode(0x00, "QUERY");

    /**
     * The 'IQuery' DNS OpCode, as defined in <a href="https://tools.ietf.org/html/rfc1035">RFC1035</a>.
     */
    public static readonly DnsOpCode IQUERY = new DnsOpCode(0x01, "IQUERY");

    /**
     * The 'Status' DNS OpCode, as defined in <a href="https://tools.ietf.org/html/rfc1035">RFC1035</a>.
     */
    public static readonly DnsOpCode STATUS = new DnsOpCode(0x02, "STATUS");

    /**
     * The 'Notify' DNS OpCode, as defined in <a href="https://tools.ietf.org/html/rfc1996">RFC1996</a>.
     */
    public static readonly DnsOpCode NOTIFY = new DnsOpCode(0x04, "NOTIFY");

    /**
     * The 'Update' DNS OpCode, as defined in <a href="https://tools.ietf.org/html/rfc2136">RFC2136</a>.
     */
    public static readonly DnsOpCode UPDATE = new DnsOpCode(0x05, "UPDATE");

    /**
     * Returns the {@link DnsOpCode} instance of the specified byte value.
     */
    public static DnsOpCode ValueOf(int b)
    {
        switch (b)
        {
        case 0x00:
            return QUERY;
        case 0x01:
            return IQUERY;
        case 0x02:
            return STATUS;
        case 0x04:
            return NOTIFY;
        case 0x05:
            return UPDATE;
        default:
            break;
        }

        return new DnsOpCode(b);
    }

    private readonly byte byteValue;
    private readonly string name;
    private string text;

    private DnsOpCode(int byteValue) : this(byteValue, "UNKNOWN")
    {
    }

    public DnsOpCode(int byteValue, string name)
    {
        this.byteValue = unchecked((byte) byteValue);
        this.name = CheckNotNull(name, "name");
    }

    public byte ByteValue()
    {
        return byteValue;
    }

    // Reinterpret the opcode as signed to preserve the hash for values 128 through 255.
    public override int GetHashCode()
    {
        return unchecked((sbyte) byteValue);
    }

    public override bool Equals(object obj)
    {
        if (this == obj)
        {
            return true;
        }

        if (!(obj is DnsOpCode))
        {
            return false;
        }

        return byteValue == ((DnsOpCode) obj).byteValue;
    }

    public int CompareTo(DnsOpCode o)
    {
        return unchecked((sbyte) byteValue) - unchecked((sbyte) o.byteValue);
    }

    public override string ToString()
    {
        string text = this.text;
        if (text == null)
        {
            this.text = text = name + '(' + byteValue.ToString(CultureInfo.InvariantCulture) + ')';
        }

        return text;
    }
}
