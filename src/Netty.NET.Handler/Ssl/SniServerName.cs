/*
 * Copyright 2016 The Netty Project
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
using System.Text;

namespace Netty.NET.Handler.Ssl;

// Preserve the encoded host_name even when it cannot be represented as an SNIHostName.
internal sealed class SniServerName : IEquatable<SniServerName>
{
    private readonly byte[] _encoded;
    internal string AsciiName { get; }
    internal int Type => 0;

    internal SniServerName(string hostname)
    {
        _encoded = Encoding.UTF8.GetBytes(hostname);
        if (ReferenceCountedOpenSslEngine.IsValidHostNameForSNI(hostname) && !hostname.EndsWith('.'))
        {
            AsciiName = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(hostname);
        }
    }

    internal byte[] GetEncoded()
    {
        return (byte[])_encoded.Clone();
    }

    public bool Equals(SniServerName other)
    {
        if (other == null)
        {
            return false;
        }

        return AsciiName == null ? _encoded.AsSpan().SequenceEqual(other._encoded)
            : StringComparer.OrdinalIgnoreCase.Equals(AsciiName, other.AsciiName);
    }

    public override bool Equals(object obj)
    {
        return Equals(obj as SniServerName);
    }

    public override int GetHashCode()
    {
        if (AsciiName != null)
        {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(AsciiName);
        }

        var hash = new HashCode();
        hash.AddBytes(_encoded);
        return hash.ToHashCode();
    }
}
