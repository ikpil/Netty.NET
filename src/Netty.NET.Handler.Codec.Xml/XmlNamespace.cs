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

namespace Netty.NET.Handler.Codec.Xml;

/**
 * XML namespace is part of XML element.
 */
public class XmlNamespace
{

    private readonly string prefix;
    private readonly string uri;

    public XmlNamespace(string prefix, string uri)
    {
        this.prefix = prefix;
        this.uri = uri;
    }

    public virtual string Prefix()
    {
        return prefix;
    }

    public virtual string Uri()
    {
        return uri;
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

        XmlNamespace that = (XmlNamespace) o;

        if (prefix != null ? !prefix.Equals(that.prefix) : that.prefix != null)
        {
            return false;
        }
        if (uri != null ? !uri.Equals(that.uri) : that.uri != null)
        {
            return false;
        }

        return true;
    }

    public override int GetHashCode()
    {
        int result = prefix != null ? prefix.GetHashCode() : 0;
        result = 31 * result + (uri != null ? uri.GetHashCode() : 0);
        return result;
    }

    public override string ToString()
    {
        return "XmlNamespace{" +
                "prefix='" + (prefix ?? "null") + '\'' +
                ", uri='" + (uri ?? "null") + '\'' +
                '}';
    }

}
