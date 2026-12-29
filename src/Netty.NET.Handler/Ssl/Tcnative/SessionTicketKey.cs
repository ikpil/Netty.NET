/*
 * Copyright 2016 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal sealed class SessionTicketKey
{
    internal const int NAME_SIZE = 16;
    internal const int HMAC_KEY_SIZE = 16;
    internal const int AES_KEY_SIZE = 16;
    internal const int TICKET_KEY_SIZE = NAME_SIZE + HMAC_KEY_SIZE + AES_KEY_SIZE;

    // SSLContext accesses the arrays directly to avoid cloning them.
    internal readonly byte[] name;
    internal readonly byte[] hmacKey;
    internal readonly byte[] aesKey;

    internal SessionTicketKey(byte[] name, byte[] hmacKey, byte[] aesKey)
    {
        if (name == null || name.Length != NAME_SIZE)
        {
            throw new ArgumentException("Length of name should be " + NAME_SIZE);
        }

        if (hmacKey == null || hmacKey.Length != HMAC_KEY_SIZE)
        {
            throw new ArgumentException("Length of hmacKey should be " + HMAC_KEY_SIZE);
        }

        if (aesKey == null || aesKey.Length != AES_KEY_SIZE)
        {
            throw new ArgumentException("Length of aesKey should be " + AES_KEY_SIZE);
        }

        this.name = name;
        this.hmacKey = hmacKey;
        this.aesKey = aesKey;
    }

    internal byte[] GetName()
    {
        return (byte[])name.Clone();
    }

    internal byte[] GetHmacKey()
    {
        return (byte[])hmacKey.Clone();
    }

    internal byte[] GetAesKey()
    {
        return (byte[])aesKey.Clone();
    }
}
