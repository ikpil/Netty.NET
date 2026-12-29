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
using System.Globalization;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslSessionId
{
    private readonly byte[] id;
    private readonly int hashCode;

    internal static readonly OpenSslSessionId NULL_ID = new OpenSslSessionId(Array.Empty<byte>());

    internal OpenSslSessionId(byte[] id)
    {
        // Take ownership. Java Arrays.hashCode uses signed bytes.
        this.id = id;
        if (id == null)
        {
            return;
        }

        hashCode = 1;
        foreach (byte value in id)
        {
            hashCode = unchecked(31 * hashCode + (sbyte)value);
        }
    }

    public override bool Equals(object obj)
    {
        if (ReferenceEquals(this, obj))
        {
            return true;
        }

        if (obj is not OpenSslSessionId other)
        {
            return false;
        }

        if (id == null || other.id == null)
        {
            return id == other.id;
        }

        return id.AsSpan().SequenceEqual(other.id);
    }

    public override string ToString()
    {
        if (id == null)
        {
            return "OpenSslSessionId{id=null}";
        }

        string[] values = Array.ConvertAll(id, value => unchecked((sbyte)value).ToString(CultureInfo.InvariantCulture));
        return "OpenSslSessionId{id=[" + string.Join(", ", values) + "]}";
    }

    public override int GetHashCode()
    {
        return hashCode;
    }

    internal byte[] CloneBytes()
    {
        return (byte[])id.Clone();
    }
}
