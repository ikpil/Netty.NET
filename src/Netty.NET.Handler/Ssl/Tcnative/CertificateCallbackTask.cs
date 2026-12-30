/*
 * Copyright 2019 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal sealed class CertificateCallbackTask : SSLTask
{
    private readonly byte[] keyTypeBytes;
    private readonly byte[][] asn1DerEncodedPrincipals;
    private readonly ICertificateCallback callback;

    internal CertificateCallbackTask(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] asn1DerEncodedPrincipals,
        ICertificateCallback callback) : base(ssl)
    {
        this.keyTypeBytes = keyTypeBytes;
        this.asn1DerEncodedPrincipals = asn1DerEncodedPrincipals;
        this.callback = callback;
    }

    protected override void RunTask(SSL.Connection ssl, Action<int> taskCallback)
    {
        try
        {
            callback.Handle(ssl, keyTypeBytes, asn1DerEncodedPrincipals);
            taskCallback(1);
        }
        catch (Exception)
        {
            // OpenSSL consumes the failure on the next handshake call.
            taskCallback(0);
        }
    }
}
