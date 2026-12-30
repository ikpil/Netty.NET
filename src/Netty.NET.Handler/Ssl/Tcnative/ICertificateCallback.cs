/*
 * Copyright 2018 The Netty Project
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

namespace Netty.NET.Handler.Ssl.Tcnative;

internal interface ICertificateCallback
{
    const byte TLS_CT_RSA_SIGN = 1;
    const byte TLS_CT_DSS_SIGN = 2;
    const byte TLS_CT_RSA_FIXED_DH = 3;
    const byte TLS_CT_DSS_FIXED_DH = 4;
    const byte TLS_CT_ECDSA_SIGN = 64;
    const byte TLS_CT_RSA_FIXED_ECDH = 65;
    const byte TLS_CT_ECDSA_FIXED_ECDH = 66;

    void Handle(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] asn1DerEncodedPrincipals);
}
