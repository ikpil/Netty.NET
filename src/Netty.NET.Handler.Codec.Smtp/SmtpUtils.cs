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
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using Netty.NET.Common;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec.Smtp;

internal static class SmtpUtils
{

    internal static IList<ICharSequence> ToUnmodifiableList(params ICharSequence[] sequences)
    {
        if (sequences == null || sequences.Length == 0)
        {
            return ReadOnlyCollection<ICharSequence>.Empty;
        }

        return Array.AsReadOnly(sequences);
    }

    /**
     * Validates SMTP parameters to prevent SMTP command injection.
     * Throws IllegalArgumentException if any parameter contains CRLF sequences.
     */
    internal static void ValidateSMTPParameters(params ICharSequence[] parameters)
    {
        if (parameters != null)
        {
            foreach (ICharSequence parameter in parameters)
            {
                if (parameter != null)
                {
                    ValidateSMTPParameter(parameter);
                }
            }
        }
    }

    /**
     * Validates SMTP parameters to prevent SMTP command injection.
     * Throws IllegalArgumentException if any parameter contains CRLF sequences.
     */
    internal static void ValidateSMTPParameters(IList<ICharSequence> parameters)
    {
        if (parameters != null)
        {
            foreach (ICharSequence parameter in parameters)
            {
                if (parameter != null)
                {
                    ValidateSMTPParameter(parameter);
                }
            }
        }
    }

    internal static void ValidateSMTPParameter(ICharSequence parameter)
    {
        if (parameter is StringCharSequence)
        {
            StringCharSequence paramStr = (StringCharSequence) parameter;
            if (paramStr.IndexOf('\r') != -1 || paramStr.IndexOf('\n') != -1)
            {
                throw new ArgumentException("SMTP parameter contains CRLF characters: " + parameter);
            }
        }
        else
        {
            for (int i = 0; i < parameter.Length(); i++)
            {
                char c = parameter.CharAt(i);
                if (c == '\r' || c == '\n')
                {
                    throw new ArgumentException("SMTP parameter contains CRLF characters: " + parameter);
                }
            }
        }
    }

    internal static bool ListEquals(IList<ICharSequence> a, IList<ICharSequence> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!Equals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static int ListHashCode(IList<ICharSequence> list)
    {
        int hashCode = 1;

        foreach (ICharSequence e in list)
        {
            hashCode = 31 * hashCode + (e == null ? 0 : e.GetHashCode());
        }

        return hashCode;
    }

    internal static string ListToString(IList<ICharSequence> list)
    {
        StringBuilder sb = new StringBuilder("[");

        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(list[i] == null ? "null" : list[i].ToString());
        }

        return sb.Append(']').ToString();
    }
}
