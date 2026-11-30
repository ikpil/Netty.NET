/*
 * Copyright 2015 The Netty Project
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
using System.Collections.Generic;

namespace Netty.NET.Buffer;

/**
 * Expose metrics for an arena.
 */
/// <remarks>NumThreadCaches counts physical-thread arena bindings, even with zero cache sizes.
/// Terminated-thread bindings are reclaimed by the allocator on new thread assignment,
/// allocator binding-count reads, explicit cleanup or shutdown; individual arena counts
/// reflect the last such cleanup. Live buffer reservations do not depend on thread bindings.
/// Properties are individually synchronized; separate reads are not one snapshot.
/// Explicit shutdown keeps active reservations in the byte/chunk counts until returned.</remarks>
public interface IPoolArenaMetric : ISizeClassesMetric
{
    /**
     * Returns the number of thread caches backed by this arena.
     */
    int NumThreadCaches();

    /**
     * Returns the number of tiny sub-pages for the arena.
     *
     * @deprecated Tiny sub-pages have been merged into small sub-pages.
     */
    [Obsolete("Tiny allocations have been merged into small allocations.")]
    int NumTinySubpages();

    /**
     * Returns the number of small sub-pages for the arena.
     */
    int NumSmallSubpages();

    /**
     * Returns the number of chunk lists for the arena.
     */
    int NumChunkLists();

    /**
     * Returns an unmodifiable {@link List} which holds {@link PoolSubpageMetric}s for tiny sub-pages.
     *
     * @deprecated Tiny sub-pages have been merged into small sub-pages.
     */
    [Obsolete("Tiny allocations have been merged into small allocations.")]
    IReadOnlyList<IPoolSubpageMetric> TinySubpages();

    /**
     * Returns an unmodifiable {@link List} which holds {@link PoolSubpageMetric}s for small sub-pages.
     */
    IReadOnlyList<IPoolSubpageMetric> SmallSubpages();

    /**
     * Returns an unmodifiable {@link List} which holds {@link PoolChunkListMetric}s.
     */
    IReadOnlyList<IPoolChunkListMetric> ChunkLists();

    /**
     * Return the number of allocations done via the arena. This includes all sizes.
     */
    long NumAllocations();

    /**
     * Return the number of tiny allocations done via the arena.
     *
     * @deprecated Tiny allocations have been merged into small allocations.
     */
    [Obsolete("Tiny allocations have been merged into small allocations.")]
    long NumTinyAllocations();

    /**
     * Return the number of small allocations done via the arena.
     */
    long NumSmallAllocations();

    /**
     * Return the number of normal allocations done via the arena.
     */
    long NumNormalAllocations();

    /**
     * Return the number of huge allocations done via the arena.
     */
    long NumHugeAllocations();

    /**
     * Return the number of chunks allocations done via the arena, or -1 if not defined.
     */
    long NumChunkAllocations();

    /**
     * Return the number of deallocations done via the arena. This includes all sizes.
     */
    long NumDeallocations();

    /**
     * Return the number of tiny deallocations done via the arena.
     *
     * @deprecated Tiny deallocations have been merged into small deallocations.
     */
    [Obsolete("Tiny allocations have been merged into small allocations.")]
    long NumTinyDeallocations();

    /**
     * Return the number of small deallocations done via the arena.
     */
    long NumSmallDeallocations();

    /**
     * Return the number of normal deallocations done via the arena.
     */
    long NumNormalDeallocations();

    /**
     * Return the number of huge deallocations done via the arena.
     */
    long NumHugeDeallocations();

    /**
     * Return the number of chunk deallocations done via the arena, or -1 if nor defined.
     */
    long NumChunkDeallocations();

    /**
     * Return the number of currently active allocations.
     */
    long NumActiveAllocations();

    /**
     * Return the number of currently active tiny allocations.
     *
     * @deprecated Tiny allocations have been merged into small allocations.
     */
    [Obsolete("Tiny allocations have been merged into small allocations.")]
    long NumActiveTinyAllocations();

    /**
     * Return the number of currently active small allocations.
     */
    long NumActiveSmallAllocations();

    /**
     * Return the number of currently active normal allocations.
     */
    long NumActiveNormalAllocations();

    /**
     * Return the number of currently active huge allocations.
     */
    long NumActiveHugeAllocations();

    /**
     * Return the number of currently active chunks, or -1 if not defined
     */
    long NumActiveChunks();

    /**
     * Return the number of active bytes that are currently allocated by the arena.
     */
    long NumActiveBytes();
}
