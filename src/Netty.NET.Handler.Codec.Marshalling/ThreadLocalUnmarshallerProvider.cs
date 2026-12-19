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
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Marshalling;

public class ThreadLocalUnmarshallerProvider : IUnmarshallerProvider
{
    private readonly FastThreadLocal<IUnmarshaller> _unmarshallers = new FastThreadLocal<IUnmarshaller>();
    private readonly Func<IUnmarshaller> _factory;

    public ThreadLocalUnmarshallerProvider(Func<IUnmarshaller> factory)
    {
        _factory = factory;
    }

    public virtual IUnmarshaller GetUnmarshaller(IChannelHandlerContext ctx)
    {
        IUnmarshaller unmarshaller = _unmarshallers.Get();
        if (unmarshaller == null)
        {
            unmarshaller = _factory();
            _unmarshallers.Set(unmarshaller);
        }

        return unmarshaller;
    }
}
