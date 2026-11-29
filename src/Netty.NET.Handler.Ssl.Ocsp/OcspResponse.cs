/*
 * Copyright 2022 The Netty Project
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
using System.Globalization;

namespace Netty.NET.Handler.Ssl.Ocsp;

public class OcspResponse
{
    private readonly Status status;
    private readonly DateTimeOffset thisUpdate;
    private readonly DateTimeOffset? nextUpdate;

    public OcspResponse(Status status, DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate)
    {
        this.status = status;
        this.thisUpdate = thisUpdate;
        this.nextUpdate = nextUpdate; // The 'nextUpdate' field is optional.
    }

    /**
     * The OCSP response status, saying if the certificate is valid or not.
     */
    public Status GetStatus()
    {
        return status;
    }

    /**
     * The date of the given OCSP update, never {@code null}.
     */
    public DateTimeOffset ThisUpdate()
    {
        return thisUpdate;
    }

    /**
     * The future date of the next OCSP update, if any.
     * This field is optional, and if {@code null}, indicates that an update is available at any time.
     */
    public DateTimeOffset? NextUpdate()
    {
        return nextUpdate;
    }

    public override string ToString()
    {
        return "OcspResponse{" +
                "status=" + status +
                ", thisUpdate=" + JavaDateString(thisUpdate) +
                ", nextUpdate=" + (nextUpdate == null ? "null" : JavaDateString(nextUpdate.Value)) +
                '}';
    }

    private static string JavaDateString(DateTimeOffset date)
    {
        return date.UtcDateTime.ToString("ddd MMM dd HH:mm:ss 'UTC' yyyy", CultureInfo.InvariantCulture);
    }

    public enum Status
    {
        /**
         * Certificate is valid
         */
        VALID,

        /**
         * Certificate is revoked
         */
        REVOKED,

        /**
         * Certificate status is unknown
         */
        UNKNOWN
    }
}
