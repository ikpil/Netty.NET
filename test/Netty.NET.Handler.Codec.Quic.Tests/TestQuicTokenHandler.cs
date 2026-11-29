/*
 * Copyright 2024 The Netty Project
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

using System.Net;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Quic.Tests;

// The MsQuic backend validates its own retry tokens and does not use this handler.
internal sealed class TestQuicTokenHandler : IQuicTokenHandler
{
    public static readonly IQuicTokenHandler INSTANCE = new TestQuicTokenHandler();

    public bool WriteToken(ByteBuf @out, ByteBuf dcid, IPEndPoint address)
    {
        return InsecureQuicTokenHandler.INSTANCE.WriteToken(@out, dcid, address);
    }

    public int ValidateToken(ByteBuf token, IPEndPoint address)
    {
        return InsecureQuicTokenHandler.INSTANCE.ValidateToken(token, address);
    }

    public int MaxTokenLength()
    {
        return InsecureQuicTokenHandler.INSTANCE.MaxTokenLength();
    }

    private TestQuicTokenHandler()
    {
    }
}
