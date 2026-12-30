/*
 * Copyright 2026 The Netty Project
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
using System.Collections.Concurrent;
using System.Diagnostics;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslEngineMap
{
    // A long-lived context must not prevent a leaked connection from being finalized.
    private readonly ConcurrentDictionary<IntPtr, WeakReference<SSL.Connection>> _engines = new();

    internal void Add(IntPtr ssl, SSL.Connection engine)
    {
        var reference = new WeakReference<SSL.Connection>(engine);
        bool added = _engines.TryAdd(ssl, reference);
        Debug.Assert(added, $"OpenSslEngineMap already had an entry for SSL* 0x{ssl:x}");
        if (!added)
        {
            _engines[ssl] = reference;
        }
    }

    internal void Remove(IntPtr ssl)
    {
        _engines.TryRemove(ssl, out _);
    }

    internal SSL.Connection Get(IntPtr ssl)
    {
        return _engines.TryGetValue(ssl, out var reference) && reference.TryGetTarget(out var engine)
            ? engine
            : null;
    }
}
