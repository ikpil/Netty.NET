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

namespace Netty.NET.Handler.Codec.Socks;

// The @Deprecated fromByte(byte), whose @deprecated text names valueOf(byte) as the replacement, is not ported.
public sealed class SocksAddressType
{
    public static readonly SocksAddressType IPv4 = new SocksAddressType(nameof(IPv4), (byte) 0x01);
    public static readonly SocksAddressType DOMAIN = new SocksAddressType(nameof(DOMAIN), (byte) 0x03);
    public static readonly SocksAddressType IPv6 = new SocksAddressType(nameof(IPv6), (byte) 0x04);
    public static readonly SocksAddressType UNKNOWN = new SocksAddressType(nameof(UNKNOWN), (byte) 0xff);

    private static readonly SocksAddressType[] VALUES = { IPv4, DOMAIN, IPv6, UNKNOWN };

    private readonly byte b;
    private readonly string name;

    private SocksAddressType(string name, byte b)
    {
        this.name = name;
        this.b = b;
    }

    public static SocksAddressType[] Values()
    {
        return (SocksAddressType[]) VALUES.Clone();
    }

    public static SocksAddressType ValueOf(byte b)
    {
        foreach (SocksAddressType code in Values())
        {
            if (code.b == b)
            {
                return code;
            }
        }

        return UNKNOWN;
    }

    public byte ByteValue()
    {
        return b;
    }

    public override string ToString()
    {
        return name;
    }
}
