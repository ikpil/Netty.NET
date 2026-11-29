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
 * XML entity reference ... {@code &#nnnn;}
 */
public class XmlEntityReference
{

    private readonly string name;
    private readonly string text;

    public XmlEntityReference(string name, string text)
    {
        this.name = name;
        this.text = text;
    }

    public virtual string Name()
    {
        return name;
    }

    public virtual string Text()
    {
        return text;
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

        XmlEntityReference that = (XmlEntityReference) o;

        if (name != null ? !name.Equals(that.name) : that.name != null)
        {
            return false;
        }

        return text != null ? text.Equals(that.text) : that.text == null;
    }

    public override int GetHashCode()
    {
        int result = name != null ? name.GetHashCode() : 0;
        result = 31 * result + (text != null ? text.GetHashCode() : 0);
        return result;
    }

    public override string ToString()
    {
        return "XmlEntityReference{" +
                "name='" + (name ?? "null") + '\'' +
                ", text='" + (text ?? "null") + '\'' +
                '}';
    }
}
