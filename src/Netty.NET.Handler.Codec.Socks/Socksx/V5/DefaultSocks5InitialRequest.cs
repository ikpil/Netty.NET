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

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using Netty.NET.Common.Internal;
using static Netty.NET.Common.Internal.ObjectUtil;

namespace Netty.NET.Handler.Codec.Socksx.V5;

/**
 * The default {@link Socks5InitialRequest}.
 */
public class DefaultSocks5InitialRequest : AbstractSocks5Message, ISocks5InitialRequest
{

    private readonly IList<Socks5AuthMethod> authMethods;

    public DefaultSocks5InitialRequest(params Socks5AuthMethod[] authMethods)
    {
        ObjectUtil.CheckNotNull(authMethods, "authMethods");

        List<Socks5AuthMethod> list = new List<Socks5AuthMethod>(authMethods.Length);

        foreach (Socks5AuthMethod m in authMethods)
        {
            if (m == null)
            {
                break;
            }

            list.Add(m);
        }

        CheckNonEmpty(list, "list");

        this.authMethods = new ReadOnlyCollection<Socks5AuthMethod>(list);
    }

    public DefaultSocks5InitialRequest(IEnumerable<Socks5AuthMethod> authMethods)
    {
        ObjectUtil.CheckNotNull(authMethods, nameof(authMethods));

        List<Socks5AuthMethod> list = new List<Socks5AuthMethod>();

        foreach (Socks5AuthMethod m in authMethods)
        {
            if (m == null)
            {
                break;
            }

            list.Add(m);
        }

        CheckNonEmpty(list, "list");

        this.authMethods = new ReadOnlyCollection<Socks5AuthMethod>(list);
    }

    public virtual IList<Socks5AuthMethod> AuthMethods()
    {
        return authMethods;
    }

    public override string ToString()
    {
        StringBuilder buf = new StringBuilder(StringUtil.SimpleClassName(this));

        DecoderResult decoderResult = DecoderResult();
        if (!decoderResult.IsSuccess())
        {
            buf.Append("(decoderResult: ");
            buf.Append(decoderResult);
            buf.Append(", authMethods: ");
        }
        else
        {
            buf.Append("(authMethods: ");
        }

        buf.Append('[').AppendJoin(", ", AuthMethods()).Append(']');
        buf.Append(')');

        return buf.ToString();
    }
}
