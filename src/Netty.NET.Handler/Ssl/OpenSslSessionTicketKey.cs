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

using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

/// <summary>Session ticket key.</summary>
public sealed class OpenSslSessionTicketKey
{
    public const int NAME_SIZE = SessionTicketKey.NAME_SIZE;
    public const int HMAC_KEY_SIZE = SessionTicketKey.HMAC_KEY_SIZE;
    public const int AES_KEY_SIZE = SessionTicketKey.AES_KEY_SIZE;
    public const int TICKET_KEY_SIZE = SessionTicketKey.TICKET_KEY_SIZE;

    internal readonly SessionTicketKey key;

    public OpenSslSessionTicketKey(byte[] name, byte[] hmacKey, byte[] aesKey)
    {
        key = new SessionTicketKey((byte[])name.Clone(), (byte[])hmacKey.Clone(), (byte[])aesKey.Clone());
    }

    public byte[] Name()
    {
        return (byte[])key.GetName().Clone();
    }

    public byte[] HmacKey()
    {
        return (byte[])key.GetHmacKey().Clone();
    }

    public byte[] AesKey()
    {
        return (byte[])key.GetAesKey().Clone();
    }
}
