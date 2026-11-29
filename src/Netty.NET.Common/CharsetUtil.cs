/*
 * Copyright 2012 The Netty Project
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
using System.Collections.Generic;
using System.Text;

namespace Netty.NET.Common;

/**
 * A utility class that provides various common operations and constants
 * related with {@link Charset} and its relevant classes.
 */
// CLR: the charset constants and the cached encoders/decoders of the Java class are System.Text.Encoding with
// caller-selected fallbacks, so the class holds only the CLR-only ForName, the counterpart of
// java.nio.charset.Charset.forName(String) that the codec modules share.
public static class CharsetUtil
{
    // Resolve Java charset aliases before asking .NET for an encoding. Java UTF-16 defaults to big-endian, while .NET
    // UTF-16 defaults to little-endian.
    public static Encoding ForName(string charsetName)
    {
        if (charsetName == null)
        {
            throw new ArgumentException("Null charset name");
        }

        CheckName(charsetName);
        if (STANDARD_CHARSETS.TryGetValue(charsetName, out Encoding charset))
        {
            return charset;
        }

        return Encoding.GetEncoding(charsetName);
    }

    private static void CheckName(string s)
    {
        int n = s.Length;
        if (n == 0)
        {
            throw new ArgumentException(s);
        }

        for (int i = 0; i < n; i++)
        {
            char c = s[i];
            if (c >= 'A' && c <= 'Z')
            {
                continue;
            }
            if (c >= 'a' && c <= 'z')
            {
                continue;
            }
            if (c >= '0' && c <= '9')
            {
                continue;
            }
            if (c == '-' && i != 0)
            {
                continue;
            }
            if (c == '+' && i != 0)
            {
                continue;
            }
            if (c == ':' && i != 0)
            {
                continue;
            }
            if (c == '_' && i != 0)
            {
                continue;
            }
            if (c == '.' && i != 0)
            {
                continue;
            }

            throw new ArgumentException(s);
        }
    }

    private static readonly Dictionary<string, Encoding> STANDARD_CHARSETS = NewStandardCharsets();

    private static Dictionary<string, Encoding> NewStandardCharsets()
    {
        Dictionary<string, Encoding> map = new Dictionary<string, Encoding>(StringComparer.OrdinalIgnoreCase);
        Add(map, Encoding.UTF8, "UTF-8", "UTF8", "unicode-1-1-utf-8");
        Add(map, Encoding.ASCII, "US-ASCII", "iso-ir-6", "ANSI_X3.4-1986", "ISO_646.irv:1991", "ASCII", "ISO646-US",
            "us", "IBM367", "cp367", "csASCII", "default", "646", "iso_646.irv:1983", "ANSI_X3.4-1968", "ascii7");
        Add(map, Encoding.Latin1, "ISO-8859-1", "iso-ir-100", "ISO_8859-1", "latin1", "l1", "IBM819", "cp819",
            "csISOLatin1", "819", "IBM-819", "ISO8859_1", "ISO_8859-1:1987", "ISO_8859_1", "8859_1", "ISO8859-1");
        Add(map, new UnicodeEncoding(true, false), "UTF-16BE", "UTF_16BE", "ISO-10646-UCS-2", "X-UTF-16BE",
            "UnicodeBigUnmarked");
        Add(map, new UnicodeEncoding(false, false), "UTF-16LE", "UTF_16LE", "X-UTF-16LE", "UnicodeLittleUnmarked");
        Add(map, new UnicodeEncoding(true, false), "UTF-16", "UTF_16", "utf16", "unicode", "UnicodeBig");
        return map;
    }

    private static void Add(Dictionary<string, Encoding> map, Encoding charset, params string[] names)
    {
        foreach (string name in names)
        {
            map[name] = charset;
        }
    }
}
