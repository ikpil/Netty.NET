/*
 * Copyright 2024 The Netty Project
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
using System.Numerics;
using System.Security.Cryptography.X509Certificates;

namespace Netty.NET.PkiTesting;

// Use a Unix millisecond timestamp for the CRL sequence number. Identify the authority by issuer and serial because
// the certificate builder omits the subject key identifier.
internal sealed class CertificateList
{
    private readonly X509Bundle issuer;
    private readonly DateTimeOffset thisUpdate;
    private readonly DateTimeOffset nextUpdate;
    private readonly IEnumerable<KeyValuePair<BigInteger, DateTimeOffset>> revokedCerts;

    internal CertificateList(X509Bundle issuer, DateTimeOffset thisUpdate, DateTimeOffset nextUpdate,
                             IEnumerable<KeyValuePair<BigInteger, DateTimeOffset>> revokedCerts)
    {
        this.issuer = issuer;
        this.thisUpdate = thisUpdate;
        this.nextUpdate = nextUpdate;
        this.revokedCerts = revokedCerts;
    }

    internal byte[] GetEncoded(Signed signed)
    {
        CertificateRevocationListBuilder vec = new CertificateRevocationListBuilder();
        X509Certificate2 cert = issuer.GetCertificate();

        // Version 2
        foreach (KeyValuePair<BigInteger, DateTimeOffset> revokedCert in revokedCerts)
        {
            vec.AddEntry(revokedCert.Key.ToByteArray(isUnsigned: false, isBigEndian: true), revokedCert.Value);
        }

        X509AuthorityKeyIdentifierExtension authorityKeyIdentifier =
            X509AuthorityKeyIdentifierExtension.CreateFromIssuerNameAndSerialNumber(cert.IssuerName,
                                                                                   cert.SerialNumberBytes.Span);
        return vec.Build(cert.SubjectName, signed, new BigInteger(thisUpdate.ToUnixTimeMilliseconds()), nextUpdate,
                         Algorithms.SignatureHash(Algorithms.GetSigAlgName(cert)), authorityKeyIdentifier, thisUpdate);
    }
}
