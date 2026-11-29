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
 * DTD (Document Type Definition)
 */
public class XmlDTD
{

    private readonly string text;

    public XmlDTD(string text)
    {
        this.text = text;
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

        XmlDTD xmlDTD = (XmlDTD) o;

        if (text != null ? !text.Equals(xmlDTD.text) : xmlDTD.text != null)
        {
            return false;
        }

        return true;
    }

    public override int GetHashCode()
    {
        return text != null ? text.GetHashCode() : 0;
    }

    public override string ToString()
    {
        return "XmlDTD{" +
                "text='" + (text ?? "null") + '\'' +
                '}';
    }

}
