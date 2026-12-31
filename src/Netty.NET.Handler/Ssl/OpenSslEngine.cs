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

using Netty.NET.Buffer;
using Netty.NET.Common;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslEngine : ReferenceCountedOpenSslEngine
{
    private readonly bool _initialized;

    internal OpenSslEngine(ReferenceCountedOpenSslContext context, IByteBufAllocator alloc, string peerHost,
        int peerPort, bool jdkCompatibilityMode)
        : base(context, alloc, peerHost, peerPort, jdkCompatibilityMode, false)
    {
        _initialized = true;
    }

    ~OpenSslEngine()
    {
        // A failed base constructor has already released its parent.
        if (_initialized && RefCnt() > 0)
        {
            ReferenceCountUtil.SafeRelease(this);
        }
    }
}
