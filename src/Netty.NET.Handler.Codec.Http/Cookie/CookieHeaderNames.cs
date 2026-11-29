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

namespace Netty.NET.Handler.Codec.Http.Cookie;

public static class CookieHeaderNames
{
    public const string PATH = "Path";

    public const string EXPIRES = "Expires";

    public const string MAX_AGE = "Max-Age";

    public const string DOMAIN = "Domain";

    public const string SECURE = "Secure";

    public const string HTTPONLY = "HTTPOnly";

    public const string SAMESITE = "SameSite";

    public const string PARTITIONED = "Partitioned";

    /**
     * Possible values for the SameSite attribute.
     * See <a href="https://tools.ietf.org/html/draft-ietf-httpbis-rfc6265bis-05">changes to RFC6265bis</a>
     */
    public sealed class SameSite
    {
        public static readonly SameSite Lax = new SameSite(nameof(Lax));
        public static readonly SameSite Strict = new SameSite(nameof(Strict));
        public static readonly SameSite None = new SameSite(nameof(None));

        private static readonly SameSite[] VALUES = { Lax, Strict, None };

        private readonly string name;

        private SameSite(string name)
        {
            this.name = name;
        }

        public string Name()
        {
            return name;
        }

        public override string ToString()
        {
            return name;
        }

        /**
         * Return the enum value corresponding to the passed in same-site-flag, using a case insensitive comparison.
         *
         * @param name value for the SameSite Attribute
         * @return enum value for the provided name or null
         */
        internal static SameSite Of(string name)
        {
            if (name != null)
            {
                foreach (SameSite each in VALUES)
                {
                    if (string.Equals(each.Name(), name, StringComparison.OrdinalIgnoreCase))
                    {
                        return each;
                    }
                }
            }

            return null;
        }
    }

    // Unused.
}
