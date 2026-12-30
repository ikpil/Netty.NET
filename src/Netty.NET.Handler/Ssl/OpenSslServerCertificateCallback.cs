/*
 * Copyright 2016 The Netty Project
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
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslServerCertificateCallback : ICertificateCallback
{
    private readonly OpenSslKeyMaterialManager _keyManagerHolder;

    internal OpenSslServerCertificateCallback(OpenSslKeyMaterialManager keyManagerHolder)
    {
        _keyManagerHolder = keyManagerHolder;
    }

    public void Handle(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] asn1DerEncodedPrincipals)
    {
        if (ssl == null || ssl.IsClosed)
        {
            return;
        }

        try
        {
            _keyManagerHolder.SetKeyMaterialServerSide(ssl);
        }
        catch (Exception cause)
        {
            ssl.State.CallbackFailure = cause;
            throw;
        }
    }
}
