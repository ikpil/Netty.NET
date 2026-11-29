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

using Netty.NET.Common.Internal;
using Netty.NET.Handler.Codec;

namespace Netty.NET.Handler.Codec.Stomp;

/**
 * Default implementation of {@link StompHeadersSubframe}.
 */
public class DefaultStompHeadersSubframe : IStompHeadersSubframe
{

    protected readonly StompCommand command;
    protected DecoderResult decoderResult = global::Netty.NET.Handler.Codec.DecoderResult.SUCCESS;
    protected readonly DefaultStompHeaders headers;

    public DefaultStompHeadersSubframe(StompCommand command) : this(command, null)
    {
    }

    internal DefaultStompHeadersSubframe(StompCommand command, DefaultStompHeaders headers)
    {
        this.command = command;
        this.headers = headers == null ? new DefaultStompHeaders() : headers;
    }

    public StompCommand Command()
    {
        return command;
    }

    public IStompHeaders Headers()
    {
        return headers;
    }

    public DecoderResult DecoderResult()
    {
        return decoderResult;
    }

    public void SetDecoderResult(DecoderResult decoderResult)
    {
        this.decoderResult = decoderResult;
    }

    public override string ToString()
    {
        return "StompFrame{" +
            "command=" + command +
            ", headers=" + headers +
            '}';
    }
}
