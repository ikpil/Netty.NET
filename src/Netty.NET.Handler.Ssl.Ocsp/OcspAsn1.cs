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

using System;
using System.Collections.Generic;
using System.Formats.Asn1;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Netty.NET.Handler.Ssl.Ocsp;

// The types are internal: Bouncy Castle types appear only in package-private signatures of the Java module.
// OCSPException, a checked Bouncy Castle exception, is CryptographicException, as pkitesting and handler map the
// JCA's CertificateException (docs/pkitesting-porting.md); an encoding that cannot be decoded is an IOException
// ("malformed response") when the OCSPResponse is read, as OCSPResp(byte[]) throws it, and a CryptographicException
// when the BasicOCSPResponse is read (getResponseObject throws OCSPException).
internal static class OcspObjectIdentifiers
{
    // id-pkix-ocsp-nonce, OCSPObjectIdentifiers.id_pkix_ocsp_nonce (RFC 6960 section 4.4.1).
    internal const string IdPkixOcspNonce = "1.3.6.1.5.5.7.48.1.2";

    // id-pkix-ocsp-basic, OCSPObjectIdentifiers.id_pkix_ocsp_basic (RFC 6960 section 4.2.1).
    internal const string IdPkixOcspBasic = "1.3.6.1.5.5.7.48.1.1";

    // id-sha1 (OIW), the AlgorithmIdentifier of CertificateID.HASH_SHA1.
    internal const string IdSha1 = "1.3.14.3.2.26";

    internal const string IdSha256 = "2.16.840.1.101.3.4.2.1";
    internal const string IdSha384 = "2.16.840.1.101.3.4.2.2";
    internal const string IdSha512 = "2.16.840.1.101.3.4.2.3";
}

internal sealed class OcspExtension
{
    internal OcspExtension(string extnId, bool critical, byte[] extnValue)
    {
        ExtnId = extnId;
        Critical = critical;
        ExtnValue = extnValue;
    }

    internal string ExtnId { get; }

    internal bool Critical { get; }

    internal byte[] ExtnValue { get; }

    internal void Write(AsnWriter writer)
    {
        writer.PushSequence();
        writer.WriteObjectIdentifier(ExtnId);

        if (Critical)
        {
            writer.WriteBoolean(true);
        }

        writer.WriteOctetString(ExtnValue);
        writer.PopSequence();
    }

    internal static OcspExtension Read(AsnReader reader)
    {
        AsnReader sequence = reader.ReadSequence();
        string extnId = sequence.ReadObjectIdentifier();
        bool critical = false;

        if (sequence.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
        {
            critical = sequence.ReadBoolean();
        }

        byte[] extnValue = sequence.ReadOctetString();
        sequence.ThrowIfNotEmpty();

        return new OcspExtension(extnId, critical, extnValue);
    }

    internal static void WriteAll(AsnWriter writer, IReadOnlyList<OcspExtension> extensions)
    {
        writer.PushSequence();

        foreach (OcspExtension extension in extensions)
        {
            extension.Write(writer);
        }

        writer.PopSequence();
    }

    internal static List<OcspExtension> ReadAll(AsnReader reader)
    {
        AsnReader sequence = reader.ReadSequence();
        List<OcspExtension> extensions = new List<OcspExtension>();

        while (sequence.HasData)
        {
            extensions.Add(Read(sequence));
        }

        return extensions;
    }
}

internal sealed class CertificateId
{
    internal CertificateId(string hashAlgorithm, byte[] issuerNameHash, byte[] issuerKeyHash, BigInteger serialNumber)
    {
        HashAlgorithm = hashAlgorithm;
        IssuerNameHash = issuerNameHash;
        IssuerKeyHash = issuerKeyHash;
        SerialNumber = serialNumber;
    }

    internal string HashAlgorithm { get; }

    internal byte[] IssuerNameHash { get; }

    internal byte[] IssuerKeyHash { get; }

    internal BigInteger SerialNumber { get; }

    internal static CertificateId Create(string hashAlgorithm, X509Certificate2 issuer, BigInteger serialNumber)
    {
        return new CertificateId(hashAlgorithm, Hash(hashAlgorithm, issuer.SubjectName.RawData),
                Hash(hashAlgorithm, SubjectPublicKey(issuer)), serialNumber);
    }

    internal static BigInteger SerialNumberOf(X509Certificate2 certificate)
    {
        return new BigInteger(certificate.SerialNumberBytes.Span, false, true);
    }

    internal bool MatchesIssuer(X509Certificate2 issuer)
    {
        CertificateId other = Create(HashAlgorithm, issuer, SerialNumber);
        return IssuerNameHash.AsSpan().SequenceEqual(other.IssuerNameHash)
               && IssuerKeyHash.AsSpan().SequenceEqual(other.IssuerKeyHash);
    }

    internal void Write(AsnWriter writer)
    {
        writer.PushSequence();
        writer.PushSequence();
        writer.WriteObjectIdentifier(HashAlgorithm);
        writer.WriteNull();
        writer.PopSequence();
        writer.WriteOctetString(IssuerNameHash);
        writer.WriteOctetString(IssuerKeyHash);
        writer.WriteInteger(SerialNumber);
        writer.PopSequence();
    }

    internal static CertificateId Read(AsnReader reader)
    {
        AsnReader sequence = reader.ReadSequence();
        AsnReader algorithm = sequence.ReadSequence();
        string hashAlgorithm = algorithm.ReadObjectIdentifier();

        if (algorithm.HasData)
        {
            algorithm.ReadEncodedValue();
        }

        algorithm.ThrowIfNotEmpty();

        byte[] issuerNameHash = sequence.ReadOctetString();
        byte[] issuerKeyHash = sequence.ReadOctetString();
        BigInteger serialNumber = sequence.ReadInteger();
        sequence.ThrowIfNotEmpty();

        return new CertificateId(hashAlgorithm, issuerNameHash, issuerKeyHash, serialNumber);
    }

    private static byte[] SubjectPublicKey(X509Certificate2 certificate)
    {
        AsnReader spki = new AsnReader(certificate.PublicKey.ExportSubjectPublicKeyInfo(), AsnEncodingRules.DER)
                .ReadSequence();
        spki.ReadSequence();

        return spki.ReadBitString(out _);
    }

    private static byte[] Hash(string hashAlgorithm, byte[] data)
    {
        switch (hashAlgorithm)
        {
            case OcspObjectIdentifiers.IdSha1:
                return SHA1.HashData(data);
            case OcspObjectIdentifiers.IdSha256:
                return SHA256.HashData(data);
            case OcspObjectIdentifiers.IdSha384:
                return SHA384.HashData(data);
            case OcspObjectIdentifiers.IdSha512:
                return SHA512.HashData(data);
            default:
                throw new CryptographicException("problem creating ID: unsupported hash algorithm " + hashAlgorithm);
        }
    }
}

internal sealed class OcspReqBuilder
{
    private readonly List<CertificateId> requests = new List<CertificateId>();
    private IReadOnlyList<OcspExtension> requestExtensions;

    internal OcspReqBuilder AddRequest(CertificateId certificateId)
    {
        requests.Add(certificateId);
        return this;
    }

    internal OcspReqBuilder SetRequestExtensions(IReadOnlyList<OcspExtension> extensions)
    {
        requestExtensions = extensions;
        return this;
    }

    internal byte[] Build()
    {
        AsnWriter writer = new AsnWriter(AsnEncodingRules.DER);
        writer.PushSequence();
        writer.PushSequence();
        writer.PushSequence();

        foreach (CertificateId request in requests)
        {
            writer.PushSequence();
            request.Write(writer);
            writer.PopSequence();
        }

        writer.PopSequence();

        if (requestExtensions != null)
        {
            Asn1Tag tag = new Asn1Tag(TagClass.ContextSpecific, 2, true);
            writer.PushSequence(tag);
            OcspExtension.WriteAll(writer, requestExtensions);
            writer.PopSequence(tag);
        }

        writer.PopSequence();
        writer.PopSequence();

        return writer.Encode();
    }
}

internal sealed class OcspResp
{
    private readonly string responseType;
    private readonly byte[] response;

    // CLR: new OCSPResp(byte[]), which throws IOException ("malformed response: ...") for an encoding it cannot read.
    internal OcspResp(byte[] encoded)
    {
        try
        {
            AsnReader reader = new AsnReader(encoded, AsnEncodingRules.DER);
            AsnReader sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            ReadOnlyMemory<byte> status = sequence.ReadEnumeratedBytes();
            Status = (int) new BigInteger(status.Span, false, true);

            if (sequence.HasData)
            {
                AsnReader explicitTag = sequence.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                AsnReader responseBytes = explicitTag.ReadSequence();
                explicitTag.ThrowIfNotEmpty();

                responseType = responseBytes.ReadObjectIdentifier();
                response = responseBytes.ReadOctetString();
                responseBytes.ThrowIfNotEmpty();
            }

            sequence.ThrowIfNotEmpty();
        }
        catch (AsnContentException e)
        {
            throw new IOException("malformed response: " + e.Message, e);
        }
    }

    internal int Status { get; }

    internal object GetResponseObject()
    {
        if (responseType == null)
        {
            return null;
        }
        if (responseType == OcspObjectIdentifiers.IdPkixOcspBasic)
        {
            return new BasicOcspResp(response);
        }

        return response;
    }
}

internal sealed class BasicOcspResp
{
    private readonly byte[] encoded;
    private readonly byte[] tbsResponseData;
    private readonly string signatureAlgorithm;
    private readonly byte[] signature;
    private readonly byte[][] certs;
    private readonly SingleResp[] responses;
    private readonly List<OcspExtension> responseExtensions;

    internal BasicOcspResp(byte[] encoded)
    {
        this.encoded = encoded;

        try
        {
            AsnReader reader = new AsnReader(encoded, AsnEncodingRules.DER);
            AsnReader sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            tbsResponseData = sequence.ReadEncodedValue().ToArray();
            AsnReader algorithm = sequence.ReadSequence();
            signatureAlgorithm = algorithm.ReadObjectIdentifier();
            signature = sequence.ReadBitString(out _);
            List<byte[]> certificates = new List<byte[]>();

            if (sequence.HasData)
            {
                AsnReader explicitTag = sequence.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                AsnReader certSequence = explicitTag.ReadSequence();
                explicitTag.ThrowIfNotEmpty();

                while (certSequence.HasData)
                {
                    certificates.Add(certSequence.ReadEncodedValue().ToArray());
                }
            }

            sequence.ThrowIfNotEmpty();

            certs = certificates.ToArray();

            AsnReader data = new AsnReader(tbsResponseData, AsnEncodingRules.DER).ReadSequence();
            Asn1Tag versionTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (data.PeekTag().HasSameClassAndValue(versionTag))
            {
                data.ReadSequence(versionTag);
            }

            Asn1Tag responderId = data.PeekTag();
            if (responderId.TagClass != TagClass.ContextSpecific || responderId.TagValue is not (1 or 2))
            {
                throw new AsnContentException("Unexpected ResponderID tag: " + responderId);
            }

            data.ReadEncodedValue();
            data.ReadGeneralizedTime();
            AsnReader responseSequence = data.ReadSequence();
            List<SingleResp> singleResponses = new List<SingleResp>();

            while (responseSequence.HasData)
            {
                singleResponses.Add(SingleResp.Read(responseSequence));
            }

            responses = singleResponses.ToArray();
            Asn1Tag extensionsTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
            responseExtensions = new List<OcspExtension>();

            if (data.HasData && data.PeekTag().HasSameClassAndValue(extensionsTag))
            {
                AsnReader explicitTag = data.ReadSequence(extensionsTag);
                responseExtensions = OcspExtension.ReadAll(explicitTag);
                explicitTag.ThrowIfNotEmpty();
            }

            data.ThrowIfNotEmpty();
        }
        catch (AsnContentException e)
        {
            throw new CryptographicException("problem decoding object: " + e.Message, e);
        }
    }

    internal SingleResp[] GetResponses()
    {
        return (SingleResp[]) responses.Clone();
    }

    internal byte[] GetEncoded()
    {
        return (byte[]) encoded.Clone();
    }

    internal byte[][] GetCerts()
    {
        return (byte[][]) certs.Clone();
    }

    internal OcspExtension GetExtension(string oid)
    {
        foreach (OcspExtension extension in responseExtensions)
        {
            if (extension.ExtnId == oid)
            {
                return extension;
            }
        }

        return null;
    }

    internal bool IsSignatureValid(X509Certificate2 certificate)
    {
        switch (signatureAlgorithm)
        {
            case "1.2.840.113549.1.1.5":
                return VerifyRsa(certificate, HashAlgorithmName.SHA1);
            case "1.2.840.113549.1.1.11":
                return VerifyRsa(certificate, HashAlgorithmName.SHA256);
            case "1.2.840.113549.1.1.12":
                return VerifyRsa(certificate, HashAlgorithmName.SHA384);
            case "1.2.840.113549.1.1.13":
                return VerifyRsa(certificate, HashAlgorithmName.SHA512);
            case "1.2.840.10045.4.1":
                return VerifyEcdsa(certificate, HashAlgorithmName.SHA1);
            case "1.2.840.10045.4.3.2":
                return VerifyEcdsa(certificate, HashAlgorithmName.SHA256);
            case "1.2.840.10045.4.3.3":
                return VerifyEcdsa(certificate, HashAlgorithmName.SHA384);
            case "1.2.840.10045.4.3.4":
                return VerifyEcdsa(certificate, HashAlgorithmName.SHA512);
            default:
                throw new NotSupportedException("Unsupported OCSP signature algorithm: " + signatureAlgorithm);
        }
    }

    private bool VerifyRsa(X509Certificate2 certificate, HashAlgorithmName hash)
    {
        using RSA key = certificate.GetRSAPublicKey()
                ?? throw new NotSupportedException("The certificate has no RSA key for " + signatureAlgorithm);
        return key.VerifyData(tbsResponseData, signature, hash, RSASignaturePadding.Pkcs1);
    }

    private bool VerifyEcdsa(X509Certificate2 certificate, HashAlgorithmName hash)
    {
        using ECDsa key = certificate.GetECDsaPublicKey()
                ?? throw new NotSupportedException("The certificate has no EC key for " + signatureAlgorithm);
        return key.VerifyData(tbsResponseData, signature, hash, DSASignatureFormat.Rfc3279DerSequence);
    }
}

internal sealed class SingleResp
{
    private SingleResp(CertificateId certId, object certStatus, DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate)
    {
        CertId = certId;
        CertStatus = certStatus;
        ThisUpdate = thisUpdate;
        NextUpdate = nextUpdate;
    }

    internal CertificateId CertId { get; }

    internal object CertStatus { get; }

    internal DateTimeOffset ThisUpdate { get; }

    internal DateTimeOffset? NextUpdate { get; }

    internal CertificateId GetCertID()
    {
        return CertId;
    }

    internal object GetCertStatus()
    {
        return CertStatus;
    }

    internal DateTimeOffset GetThisUpdate()
    {
        return ThisUpdate;
    }

    internal DateTimeOffset? GetNextUpdate()
    {
        return NextUpdate;
    }

    internal static SingleResp Read(AsnReader reader)
    {
        AsnReader sequence = reader.ReadSequence();
        CertificateId certId = CertificateId.Read(sequence);
        object certStatus;
        Asn1Tag statusTag = sequence.PeekTag();
        if (statusTag.TagClass != TagClass.ContextSpecific)
        {
            throw new AsnContentException("Unexpected CertStatus tag: " + statusTag);
        }

        switch (statusTag.TagValue)
        {
            case 0:
                sequence.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                certStatus = null;
                break;
            case 1:
                AsnReader revokedInfo = sequence.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true));
                DateTimeOffset revocationTime = revokedInfo.ReadGeneralizedTime();
                int? reason = null;

                if (revokedInfo.HasData)
                {
                    AsnReader explicitTag = revokedInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                    reason = (int) new BigInteger(explicitTag.ReadEnumeratedBytes().Span, false, true);
                    explicitTag.ThrowIfNotEmpty();
                }

                revokedInfo.ThrowIfNotEmpty();

                certStatus = new RevokedStatus(revocationTime, reason);
                break;
            case 2:
                sequence.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 2));
                certStatus = new UnknownStatus();
                break;
            default:
                throw new AsnContentException("Unexpected CertStatus tag: " + statusTag);
        }

        DateTimeOffset thisUpdate = sequence.ReadGeneralizedTime();
        DateTimeOffset? nextUpdate = null;
        Asn1Tag nextUpdateTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(nextUpdateTag))
        {
            AsnReader explicitTag = sequence.ReadSequence(nextUpdateTag);
            nextUpdate = explicitTag.ReadGeneralizedTime();
            explicitTag.ThrowIfNotEmpty();
        }

        Asn1Tag extensionsTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
        if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(extensionsTag))
        {
            sequence.ReadEncodedValue();
        }

        sequence.ThrowIfNotEmpty();

        return new SingleResp(certId, certStatus, thisUpdate, nextUpdate);
    }
}

internal sealed class RevokedStatus
{
    internal RevokedStatus(DateTimeOffset revocationTime, int? revocationReason)
    {
        RevocationTime = revocationTime;
        RevocationReason = revocationReason;
    }

    internal DateTimeOffset RevocationTime { get; }

    internal int? RevocationReason { get; }
}

internal sealed class UnknownStatus
{
}
