/*
 * Copyright 2020 The Netty Project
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
using System.Text;
using static Netty.NET.Common.Internal.ObjectUtil;

namespace Netty.NET.Common;

/**
 * Builder that allows to build {@link Mapping}s that support
 * <a href="https://tools.ietf.org/search/rfc6125#section-6.4">DNS wildcard</a> matching.
 * @param <V> the type of the value that we map to.
 */
public class DomainWildcardMappingBuilder<T> where T : class
{
    private readonly T defaultValue;
    private readonly OrderedDictionary<string, T> map;

    /**
     * Constructor with default initial capacity of the map holding the mappings
     *
     * @param defaultValue the default value for {@link Mapping#map(Object)} )} to return
     *                     when nothing matches the input
     */
    public DomainWildcardMappingBuilder(T defaultValue)
        : this(4, defaultValue)
    {
    }

    /**
     * Constructor with initial capacity of the map holding the mappings
     *
     * @param initialCapacity initial capacity for the internal map
     * @param defaultValue    the default value for {@link Mapping#map(Object)} to return
     *                        when nothing matches the input
     */
    public DomainWildcardMappingBuilder(int initialCapacity, T defaultValue)
    {
        this.defaultValue = CheckNotNull(defaultValue, "defaultValue");
        map = new OrderedDictionary<string, T>(initialCapacity, StringComparer.Ordinal);
    }

    /**
     * Adds a mapping that maps the specified (optionally wildcard) host name to the specified output value.
     * {@code null} values are forbidden for both hostnames and values.
     * <p>
     * <a href="https://tools.ietf.org/search/rfc6125#section-6.4">DNS wildcard</a> is supported as hostname. The
     * wildcard will only match one sub-domain deep and only when wildcard is used as the most-left label.
     *
     * For example:
     *
     * <p>
     *  *.netty.io will match xyz.netty.io but NOT abc.xyz.netty.io
     * </p>
     *
     * @param hostname the host name (optionally wildcard)
     * @param output   the output value that will be returned by {@link Mapping#map(Object)}
     *                 when the specified host name matches the specified input host name
     */
    public DomainWildcardMappingBuilder<T> Add(string hostname, T output)
    {
        map[NormalizeHostName(hostname)] = CheckNotNull(output, "output");
        return this;
    }

    private string NormalizeHostName(string hostname)
    {
        CheckNotNull(hostname, "hostname");
        if (string.IsNullOrEmpty(hostname) || hostname[0] == '.')
        {
            throw new ArgumentException("Hostname '" + hostname + "' not valid");
        }

        hostname = DomainNameMapping<T>.NormalizeHostname(CheckNotNull(hostname, "hostname"));
        if (hostname[0] == '*')
        {
            if (hostname.Length < 3 || hostname[1] != '.')
            {
                throw new ArgumentException("Wildcard Hostname '" + hostname + "'not valid");
            }

            return hostname.Substring(1);
        }

        return hostname;
    }

    /**
     * Creates a new instance of an immutable {@link Mapping}.
     *
     * @return new {@link Mapping} instance
     */
    // CLR: the result is a synchronous function over an independent, shallow snapshot.
    // Delegate.ToString follows CLR behavior; its private Target retains the snapshot diagnostics.
    public Func<string, T> Build()
    {
        var snapshot = new ImmutableDomainWildcardMapping(defaultValue, map);
        return snapshot.Map;
    }

    // The delegate owns a private snapshot; the builder and its future registrations are not captured.
    private sealed class ImmutableDomainWildcardMapping
    {
        private readonly T defaultValue;
        private readonly OrderedDictionary<string, T> map;

        internal ImmutableDomainWildcardMapping(T defaultValue, OrderedDictionary<string, T> map)
        {
            this.defaultValue = defaultValue;
            this.map = new OrderedDictionary<string, T>(map, StringComparer.Ordinal);
        }

        internal T Map(string hostname)
        {
            if (hostname != null)
            {
                hostname = DomainNameMapping<T>.NormalizeHostname(hostname);

                // Let's try an exact match first
                if (map.TryGetValue(hostname, out var value))
                {
                    return value;
                }

                // No exact match, let's try a wildcard match.
                int index = hostname.IndexOf('.');
                if (index != -1 && map.TryGetValue(hostname.Substring(index), out value))
                {
                    return value;
                }
            }

            return defaultValue;
        }

        public override string ToString()
        {
            var text = new StringBuilder();
            text.Append("ImmutableDomainWildcardMapping(default: ").Append(defaultValue).Append(", map: {");
            bool first = true;

            foreach (var entry in map)
            {
                if (!first)
                {
                    text.Append(", ");
                }

                first = false;

                if (entry.Key[0] == '.')
                {
                    text.Append('*');
                }

                text.Append(entry.Key).Append('=').Append(entry.Value);
            }

            return text.Append("})").ToString();
        }
    }
}
