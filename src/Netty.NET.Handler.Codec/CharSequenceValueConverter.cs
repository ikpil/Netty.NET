/*
 * Copyright 2015 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version 2.0 (the
 * "License"); you may not use this file except in compliance with the License. You may obtain a
 * copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed under the License
 * is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express
 * or implied. See the License for the specific language governing permissions and limitations under
 * the License.
 */

using System;
using System.Globalization;
using Netty.NET.Common;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec;

/**
 * Converts to/from native types, general {@link Object}, and {@link CharSequence}s.
 */
public class CharSequenceValueConverter : IValueConverter<ICharSequence>
{
    public static readonly CharSequenceValueConverter INSTANCE = new CharSequenceValueConverter();
    private static readonly AsciiString TRUE_ASCII = new AsciiString("true");

    public virtual ICharSequence ConvertObject(object value)
    {
        if (value is ICharSequence)
        {
            return (ICharSequence) value;
        }
        if (value is bool b)
        {
            return new StringCharSequence(b ? "true" : "false");
        }
        if (value is IFormattable formattable)
        {
            return new StringCharSequence(formattable.ToString(null, CultureInfo.InvariantCulture));
        }

        return new StringCharSequence(value.ToString());
    }

    public virtual ICharSequence ConvertInt(int value)
    {
        return new StringCharSequence(value.ToString(CultureInfo.InvariantCulture));
    }

    public virtual ICharSequence ConvertLong(long value)
    {
        return new StringCharSequence(value.ToString(CultureInfo.InvariantCulture));
    }

    public virtual ICharSequence ConvertDouble(double value)
    {
        return new StringCharSequence(JdkDecimal.DoubleToString(value));
    }

    public virtual ICharSequence ConvertChar(char value)
    {
        return new StringCharSequence(value.ToString());
    }

    public virtual ICharSequence ConvertBoolean(bool value)
    {
        return new StringCharSequence(value ? "true" : "false");
    }

    public virtual ICharSequence ConvertFloat(float value)
    {
        return new StringCharSequence(JdkDecimal.FloatToString(value));
    }

    public virtual bool ConvertToBoolean(ICharSequence value)
    {
        return AsciiString.ContentEqualsIgnoreCase(value, TRUE_ASCII);
    }

    public virtual ICharSequence ConvertByte(sbyte value)
    {
        return new StringCharSequence(value.ToString(CultureInfo.InvariantCulture));
    }

    public virtual sbyte ConvertToByte(ICharSequence value)
    {
        if (value is AsciiString && value.Length() == 1)
        {
            return unchecked((sbyte) ((AsciiString) value).ByteAt(0));
        }

        return sbyte.Parse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public virtual char ConvertToChar(ICharSequence value)
    {
        return value.CharAt(0);
    }

    public virtual ICharSequence ConvertShort(short value)
    {
        return new StringCharSequence(value.ToString(CultureInfo.InvariantCulture));
    }

    public virtual short ConvertToShort(ICharSequence value)
    {
        if (value is AsciiString)
        {
            return ((AsciiString) value).ParseShort();
        }

        return short.Parse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public virtual int ConvertToInt(ICharSequence value)
    {
        if (value is AsciiString)
        {
            return ((AsciiString) value).ParseInt();
        }

        return int.Parse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public virtual long ConvertToLong(ICharSequence value)
    {
        if (value is AsciiString)
        {
            return ((AsciiString) value).ParseLong();
        }

        return long.Parse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public virtual ICharSequence ConvertTimeMillis(long value)
    {
        return new StringCharSequence(DateFormatter.Format(DateTimeOffset.FromUnixTimeMilliseconds(value)));
    }

    public virtual long ConvertToTimeMillis(ICharSequence value)
    {
        DateTimeOffset? date = DateFormatter.ParseHttpDate(value);
        if (date == null)
        {
            throw new FormatException("header can't be parsed into a Date: " + value);
        }

        return date.Value.ToUnixTimeMilliseconds();
    }

    public virtual float ConvertToFloat(ICharSequence value)
    {
        if (value is AsciiString)
        {
            return ((AsciiString) value).ParseFloat();
        }

        return float.Parse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public virtual double ConvertToDouble(ICharSequence value)
    {
        if (value is AsciiString)
        {
            return ((AsciiString) value).ParseDouble();
        }

        return double.Parse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
