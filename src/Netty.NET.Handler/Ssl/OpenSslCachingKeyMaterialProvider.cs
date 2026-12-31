/*
 * Copyright 2018 The Netty Project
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
using Netty.NET.Buffer;
using Netty.NET.Common;

namespace Netty.NET.Handler.Ssl;

// Cache key material by alias to avoid parsing the chain and key on each lookup.
// Reads are lock-free. ConcurrentDictionary factories can run more than once,
// so serialize mutations to retain or release each cache reference exactly once.
internal sealed class OpenSslCachingKeyMaterialProvider : OpenSslKeyMaterialProvider
{
    private readonly int maxCachedEntries;
    private readonly IDisposable ownedKey;
    private readonly ConcurrentDictionary<string, IOpenSslKeyMaterial> cache = new();
    private volatile bool destroyed;

    internal OpenSslCachingKeyMaterialProvider(IX509KeyManager keyManager, string password, int maxEntries,
        IDisposable ownedKey = null)
        : base(keyManager, password)
    {
        maxCachedEntries = maxEntries;
        this.ownedKey = ownedKey;
    }

    private IOpenSslKeyMaterial GetAndRetain(string alias)
    {
        if (cache.TryGetValue(alias, out IOpenSslKeyMaterial material))
        {
            try
            {
                material.Retain();
                return material;
            }
            catch (IllegalReferenceCountException)
            {
                // Eviction between lookup and retain is a cache miss.
                return null;
            }
        }

        return null;
    }

    private IOpenSslKeyMaterial PutIfAbsentAndRetain(string alias, IOpenSslKeyMaterial material)
    {
        lock (cache)
        {
            if (cache.TryGetValue(alias, out IOpenSslKeyMaterial existing))
            {
                existing.Retain();
                return existing;
            }

            material.Retain();
            cache[alias] = material;
            return material;
        }
    }

    private void RemoveAndRelease(string alias)
    {
        lock (cache)
        {
            if (cache.TryRemove(alias, out IOpenSslKeyMaterial material))
            {
                material.Release();
            }
        }
    }

    private void EvictStaleEntries()
    {
        foreach (string alias in cache.Keys)
        {
            if (KeyManager().GetCertificateChain(alias) == null)
            {
                RemoveAndRelease(alias);
            }
        }
    }

    internal override IOpenSslKeyMaterial ChooseKeyMaterial(IByteBufAllocator allocator, string alias)
    {
        IOpenSslKeyMaterial material = GetAndRetain(alias);
        if (material == null)
        {
            material = base.ChooseKeyMaterial(allocator, alias);
            if (material == null)
            {
                return null;
            }

            if (cache.Count >= maxCachedEntries)
            {
                EvictStaleEntries();
                if (cache.Count >= maxCachedEntries)
                {
                    return material;
                }
            }

            // Another thread may have inserted the alias first.
            IOpenSslKeyMaterial old = PutIfAbsentAndRetain(alias, material);
            if (old != material)
            {
                material.Release();
                material = old;
            }
            else if (destroyed)
            {
                // We may have inserted an entry after destruction. Help with cleanup.
                RemoveAndReleaseAllEntries();
            }
        }

        return material;
    }

    internal int CacheSize()
    {
        return cache.Count;
    }

    internal override void Destroy()
    {
        destroyed = true;
        try
        {
            RemoveAndReleaseAllEntries();
        }
        finally
        {
            try
            {
                base.Destroy();
            }
            finally
            {
                // Only the key handle opened by the .NET factory belongs to this provider.
                ownedKey?.Dispose();
            }
        }
    }

    private void RemoveAndReleaseAllEntries()
    {
        do
        {
            foreach (string alias in cache.Keys)
            {
                RemoveAndRelease(alias);
            }
        }
        while (!cache.IsEmpty);
    }
}
