/*
 * Copyright 2014 The Netty Project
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

using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Netty.NET.Handler.Codec.Xml;

/**
 * Generic XML element in document, {@link XmlElementStart} represents open element and provides access to attributes,
 * {@link XmlElementEnd} represents closing element.
 */
public abstract class XmlElement
{

    private readonly string name;
    private readonly string @namespace;
    private readonly string prefix;

    private readonly List<XmlNamespace> namespaces = new List<XmlNamespace>();

    protected XmlElement(string name, string @namespace, string prefix)
    {
        this.name = name;
        this.@namespace = @namespace;
        this.prefix = prefix;
    }

    public virtual string Name()
    {
        return name;
    }

    public virtual string Namespace()
    {
        return @namespace;
    }

    public virtual string Prefix()
    {
        return prefix;
    }

    public virtual IList<XmlNamespace> Namespaces()
    {
        return namespaces;
    }

    public override bool Equals(object o)
    {
        if (this == o)
        {
            return true;
        }
        if (o == null || GetType() != o.GetType())
        {
            return false;
        }

        XmlElement that = (XmlElement) o;

        if (!name.Equals(that.name))
        {
            return false;
        }
        if (@namespace != null ? !@namespace.Equals(that.@namespace) : that.@namespace != null)
        {
            return false;
        }
        if (!ListEquals(namespaces, that.namespaces))
        {
            return false;
        }
        if (prefix != null ? !prefix.Equals(that.prefix) : that.prefix != null)
        {
            return false;
        }

        return true;
    }

    public override int GetHashCode()
    {
        int result = name.GetHashCode();
        result = 31 * result + (@namespace != null ? @namespace.GetHashCode() : 0);
        result = 31 * result + (prefix != null ? prefix.GetHashCode() : 0);
        result = 31 * result + ListHashCode(namespaces);
        return result;
    }

    public override string ToString()
    {
        return ", name='" + (name ?? "null") + '\'' +
                ", namespace='" + (@namespace ?? "null") + '\'' +
                ", prefix='" + (prefix ?? "null") + '\'' +
                ", namespaces=" + ListToString(namespaces);
    }

    private protected static bool ListEquals<T>(List<T> a, List<T> b)
    {
        return a.SequenceEqual(b);
    }

    private protected static int ListHashCode<T>(List<T> list)
    {
        int hashCode = 1;

        foreach (T e in list)
        {
            hashCode = 31 * hashCode + (e == null ? 0 : e.GetHashCode());
        }

        return hashCode;
    }

    private protected static string ListToString<T>(List<T> list)
    {
        StringBuilder buf = new StringBuilder("[");

        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                buf.Append(", ");
            }

            buf.Append(list[i]?.ToString() ?? "null");
        }

        return buf.Append(']').ToString();
    }

}
