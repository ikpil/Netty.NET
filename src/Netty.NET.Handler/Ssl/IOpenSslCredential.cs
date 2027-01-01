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

using Netty.NET.Common;

namespace Netty.NET.Handler.Ssl;

/// <summary>A reference-counted BoringSSL SSL_CREDENTIAL. Release it when no longer needed.</summary>
public interface IOpenSslCredential : IReferenceCounted
{
    public static bool IsAvailable()
    {
        return OpenSsl.IsAvailable() && OpenSsl.IsBoringSSL();
    }

    CredentialType Type();

    new IOpenSslCredential Retain();

    new IOpenSslCredential Retain(int increment);

    new IOpenSslCredential Touch();

    new IOpenSslCredential Touch(object hint);

    public enum CredentialType
    {
        X509,
        DELEGATED
    }
}
