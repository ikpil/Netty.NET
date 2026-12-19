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

public class ThreadLocalMarshallerProvider : IMarshallerProvider
{
    private readonly FastThreadLocal<IMarshaller> _marshallers = new FastThreadLocal<IMarshaller>();
    private readonly Func<IMarshaller> _factory;

    public ThreadLocalMarshallerProvider(Func<IMarshaller> factory)
    {
        _factory = factory;
    }

    public virtual IMarshaller GetMarshaller(IChannelHandlerContext ctx)
    {
        IMarshaller marshaller = _marshallers.Get();
        if (marshaller == null)
        {
            marshaller = _factory();
            _marshallers.Set(marshaller);
        }

        return marshaller;
    }
}
