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
using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common;

namespace Netty.NET.PkiTesting;

/**
 * Encodes a limited set of GeneralName types, no decoding is supported.
 * See ITU-T X.509 (10/2019) Section 9.3.2.1, or RFC 5280 Section 4.2.1.6.
 */
// The BCL has no GeneralName type, so each method returns the DER encoding of one GeneralName (RFC 5280 4.2.1.6,
// https://www.rfc-editor.org/rfc/rfc5280), which CertificateBuilder joins into a GeneralNames SEQUENCE in the order
// the names were added.
internal static class GeneralNameUtils
{
    internal static byte[] OtherName(string oid, byte[] value)
    {
        AsnWriter wrappedValue = new AsnWriter(AsnEncodingRules.DER);

        using (wrappedValue.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            wrappedValue.WriteObjectIdentifier(oid);

            using (wrappedValue.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                wrappedValue.WriteEncodedValue(value);
            }
        }

        return wrappedValue.Encode();
    }

    internal static byte[] Rfc822Name(string emailAddress)
    {
        SubjectAlternativeNameBuilder builder = new SubjectAlternativeNameBuilder();
        builder.AddEmailAddress(emailAddress);

        return SingleName(builder);
    }

    internal static byte[] DnsName(string dnsName)
    {
        // System.Uri lower-cases the host (DNS names compare case-insensitively) and rejects a host that java.net.URI
        // parses as a registry-based authority (getHost() null), such as a wildcard, with a UriFormatException.
        Uri uri = new Uri("ip://" + dnsName);
        string host = uri.Host;
        SubjectAlternativeNameBuilder builder = new SubjectAlternativeNameBuilder();
        builder.AddDnsName(host);

        return SingleName(builder);
    }

    internal static byte[] DirectoryName(string x500Name)
    {
        return DirectoryName(new X500DistinguishedName(x500Name));
    }

    internal static byte[] DirectoryName(X500DistinguishedName name)
    {
        AsnWriter writer = new AsnWriter(AsnEncodingRules.DER);

        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
        {
            writer.WriteEncodedValue(name.RawData);
        }

        return writer.Encode();
    }

    internal static byte[] UriName(string uri)
    {
        return UriName(new Uri(uri));
    }

    internal static byte[] UriName(Uri uri)
    {
        SubjectAlternativeNameBuilder builder = new SubjectAlternativeNameBuilder();
        builder.AddUri(uri);

        return SingleName(builder);
    }

    internal static byte[] IpAddress(string ipAddress)
    {
        if (!NetUtil.IsValidIpV4Address(ipAddress) && !NetUtil.IsValidIpV6Address(ipAddress))
        {
            throw new ArgumentException("Not a valid IP address: " + ipAddress);
        }

        SubjectAlternativeNameBuilder builder = new SubjectAlternativeNameBuilder();
        builder.AddIpAddress(new IPAddress(NetUtil.CreateByteArrayFromIpAddressString(ipAddress)));

        return SingleName(builder);
    }

    internal static byte[] RegisteredId(string oid)
    {
        AsnWriter writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteObjectIdentifier(oid, new Asn1Tag(TagClass.ContextSpecific, 8));

        return writer.Encode();
    }

    private static byte[] SingleName(SubjectAlternativeNameBuilder builder)
    {
        AsnReader names = new AsnReader(builder.Build().RawData, AsnEncodingRules.DER).ReadSequence();
        return names.ReadEncodedValue().ToArray();
    }
}
