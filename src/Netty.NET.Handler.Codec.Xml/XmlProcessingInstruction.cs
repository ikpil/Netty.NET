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
 * XML processing instruction
 */
public class XmlProcessingInstruction
{

    private readonly string data;
    private readonly string target;

    public XmlProcessingInstruction(string data, string target)
    {
        this.data = data;
        this.target = target;
    }

    public virtual string Data()
    {
        return data;
    }

    public virtual string Target()
    {
        return target;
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

        XmlProcessingInstruction that = (XmlProcessingInstruction) o;

        if (data != null ? !data.Equals(that.data) : that.data != null)
        {
            return false;
        }
        if (target != null ? !target.Equals(that.target) : that.target != null)
        {
            return false;
        }

        return true;
    }

    public override int GetHashCode()
    {
        int result = data != null ? data.GetHashCode() : 0;
        result = 31 * result + (target != null ? target.GetHashCode() : 0);
        return result;
    }

    public override string ToString()
    {
        return "XmlProcessingInstruction{" +
                "data='" + (data ?? "null") + '\'' +
                ", target='" + (target ?? "null") + '\'' +
                '}';
    }

}
