/*
 * Copyright 2016 The Netty Project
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

internal interface ICertificateRequestedCallback
{
    const byte TLS_CT_RSA_SIGN = ICertificateCallback.TLS_CT_RSA_SIGN;
    const byte TLS_CT_DSS_SIGN = ICertificateCallback.TLS_CT_DSS_SIGN;
    const byte TLS_CT_RSA_FIXED_DH = ICertificateCallback.TLS_CT_RSA_FIXED_DH;
    const byte TLS_CT_DSS_FIXED_DH = ICertificateCallback.TLS_CT_DSS_FIXED_DH;
    const byte TLS_CT_ECDSA_SIGN = ICertificateCallback.TLS_CT_ECDSA_SIGN;
    const byte TLS_CT_RSA_FIXED_ECDH = ICertificateCallback.TLS_CT_RSA_FIXED_ECDH;
    const byte TLS_CT_ECDSA_FIXED_ECDH = ICertificateCallback.TLS_CT_ECDSA_FIXED_ECDH;

    void Requested(SSL.Connection ssl, ref IntPtr certOut, ref IntPtr keyOut, byte[] keyTypeBytes,
        byte[][] asn1DerEncodedPrincipals);
}
