/*
 * Copyright 2014 The Netty Project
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
using System.Collections.Generic;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal abstract class CertificateVerifier
{
    // OpenSSL 3 x509_vfy.h values selected by tcnative native_constants.c.
    public const int X509_V_OK = 0;
    public const int X509_V_ERR_UNSPECIFIED = 1;
    public const int X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT = 2;
    public const int X509_V_ERR_UNABLE_TO_GET_CRL = 3;
    public const int X509_V_ERR_UNABLE_TO_DECRYPT_CERT_SIGNATURE = 4;
    public const int X509_V_ERR_UNABLE_TO_DECRYPT_CRL_SIGNATURE = 5;
    public const int X509_V_ERR_UNABLE_TO_DECODE_ISSUER_PUBLIC_KEY = 6;
    public const int X509_V_ERR_CERT_SIGNATURE_FAILURE = 7;
    public const int X509_V_ERR_CRL_SIGNATURE_FAILURE = 8;
    public const int X509_V_ERR_CERT_NOT_YET_VALID = 9;
    public const int X509_V_ERR_CERT_HAS_EXPIRED = 10;
    public const int X509_V_ERR_CRL_NOT_YET_VALID = 11;
    public const int X509_V_ERR_CRL_HAS_EXPIRED = 12;
    public const int X509_V_ERR_ERROR_IN_CERT_NOT_BEFORE_FIELD = 13;
    public const int X509_V_ERR_ERROR_IN_CERT_NOT_AFTER_FIELD = 14;
    public const int X509_V_ERR_ERROR_IN_CRL_LAST_UPDATE_FIELD = 15;
    public const int X509_V_ERR_ERROR_IN_CRL_NEXT_UPDATE_FIELD = 16;
    public const int X509_V_ERR_OUT_OF_MEM = 17;
    public const int X509_V_ERR_DEPTH_ZERO_SELF_SIGNED_CERT = 18;
    public const int X509_V_ERR_SELF_SIGNED_CERT_IN_CHAIN = 19;
    public const int X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY = 20;
    public const int X509_V_ERR_UNABLE_TO_VERIFY_LEAF_SIGNATURE = 21;
    public const int X509_V_ERR_CERT_CHAIN_TOO_LONG = 22;
    public const int X509_V_ERR_CERT_REVOKED = 23;
    public const int X509_V_ERR_INVALID_CA = 79;
    public const int X509_V_ERR_PATH_LENGTH_EXCEEDED = 25;
    public const int X509_V_ERR_INVALID_PURPOSE = 26;
    public const int X509_V_ERR_CERT_UNTRUSTED = 27;
    public const int X509_V_ERR_CERT_REJECTED = 28;
    public const int X509_V_ERR_SUBJECT_ISSUER_MISMATCH = 29;
    public const int X509_V_ERR_AKID_SKID_MISMATCH = 30;
    public const int X509_V_ERR_AKID_ISSUER_SERIAL_MISMATCH = 31;
    public const int X509_V_ERR_KEYUSAGE_NO_CERTSIGN = 32;
    public const int X509_V_ERR_UNABLE_TO_GET_CRL_ISSUER = 33;
    public const int X509_V_ERR_UNHANDLED_CRITICAL_EXTENSION = 34;
    public const int X509_V_ERR_KEYUSAGE_NO_CRL_SIGN = 35;
    public const int X509_V_ERR_UNHANDLED_CRITICAL_CRL_EXTENSION = 36;
    public const int X509_V_ERR_INVALID_NON_CA = 37;
    public const int X509_V_ERR_PROXY_PATH_LENGTH_EXCEEDED = 38;
    public const int X509_V_ERR_KEYUSAGE_NO_DIGITAL_SIGNATURE = 39;
    public const int X509_V_ERR_PROXY_CERTIFICATES_NOT_ALLOWED = 40;
    public const int X509_V_ERR_INVALID_EXTENSION = 41;
    public const int X509_V_ERR_INVALID_POLICY_EXTENSION = 42;
    public const int X509_V_ERR_NO_EXPLICIT_POLICY = 43;
    public const int X509_V_ERR_DIFFERENT_CRL_SCOPE = 44;
    public const int X509_V_ERR_UNSUPPORTED_EXTENSION_FEATURE = 45;
    public const int X509_V_ERR_UNNESTED_RESOURCE = 46;
    public const int X509_V_ERR_PERMITTED_VIOLATION = 47;
    public const int X509_V_ERR_EXCLUDED_VIOLATION = 48;
    public const int X509_V_ERR_SUBTREE_MINMAX = 49;
    public const int X509_V_ERR_APPLICATION_VERIFICATION = 50;
    public const int X509_V_ERR_UNSUPPORTED_CONSTRAINT_TYPE = 51;
    public const int X509_V_ERR_UNSUPPORTED_CONSTRAINT_SYNTAX = 52;
    public const int X509_V_ERR_UNSUPPORTED_NAME_SYNTAX = 53;
    public const int X509_V_ERR_CRL_PATH_VALIDATION_ERROR = 54;
    public const int X509_V_ERR_PATH_LOOP = 55;
    public const int X509_V_ERR_SUITE_B_INVALID_VERSION = 56;
    public const int X509_V_ERR_SUITE_B_INVALID_ALGORITHM = 57;
    public const int X509_V_ERR_SUITE_B_INVALID_CURVE = 58;
    public const int X509_V_ERR_SUITE_B_INVALID_SIGNATURE_ALGORITHM = 59;
    public const int X509_V_ERR_SUITE_B_LOS_NOT_ALLOWED = 60;
    public const int X509_V_ERR_SUITE_B_CANNOT_SIGN_P_384_WITH_P_256 = 61;
    public const int X509_V_ERR_HOSTNAME_MISMATCH = 62;
    public const int X509_V_ERR_EMAIL_MISMATCH = 63;
    public const int X509_V_ERR_IP_ADDRESS_MISMATCH = 64;
    public const int X509_V_ERR_DANE_NO_MATCH = 65;

    private static readonly HashSet<int> Errors =
    [
        X509_V_OK,
        X509_V_ERR_UNSPECIFIED,
        X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT,
        X509_V_ERR_UNABLE_TO_GET_CRL,
        X509_V_ERR_UNABLE_TO_DECRYPT_CERT_SIGNATURE,
        X509_V_ERR_UNABLE_TO_DECRYPT_CRL_SIGNATURE,
        X509_V_ERR_UNABLE_TO_DECODE_ISSUER_PUBLIC_KEY,
        X509_V_ERR_CERT_SIGNATURE_FAILURE,
        X509_V_ERR_CRL_SIGNATURE_FAILURE,
        X509_V_ERR_CERT_NOT_YET_VALID,
        X509_V_ERR_CERT_HAS_EXPIRED,
        X509_V_ERR_CRL_NOT_YET_VALID,
        X509_V_ERR_CRL_HAS_EXPIRED,
        X509_V_ERR_ERROR_IN_CERT_NOT_BEFORE_FIELD,
        X509_V_ERR_ERROR_IN_CERT_NOT_AFTER_FIELD,
        X509_V_ERR_ERROR_IN_CRL_LAST_UPDATE_FIELD,
        X509_V_ERR_ERROR_IN_CRL_NEXT_UPDATE_FIELD,
        X509_V_ERR_OUT_OF_MEM,
        X509_V_ERR_DEPTH_ZERO_SELF_SIGNED_CERT,
        X509_V_ERR_SELF_SIGNED_CERT_IN_CHAIN,
        X509_V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY,
        X509_V_ERR_UNABLE_TO_VERIFY_LEAF_SIGNATURE,
        X509_V_ERR_CERT_CHAIN_TOO_LONG,
        X509_V_ERR_CERT_REVOKED,
        X509_V_ERR_INVALID_CA,
        X509_V_ERR_PATH_LENGTH_EXCEEDED,
        X509_V_ERR_INVALID_PURPOSE,
        X509_V_ERR_CERT_UNTRUSTED,
        X509_V_ERR_CERT_REJECTED,
        X509_V_ERR_SUBJECT_ISSUER_MISMATCH,
        X509_V_ERR_AKID_SKID_MISMATCH,
        X509_V_ERR_AKID_ISSUER_SERIAL_MISMATCH,
        X509_V_ERR_KEYUSAGE_NO_CERTSIGN,
        X509_V_ERR_UNABLE_TO_GET_CRL_ISSUER,
        X509_V_ERR_UNHANDLED_CRITICAL_EXTENSION,
        X509_V_ERR_KEYUSAGE_NO_CRL_SIGN,
        X509_V_ERR_UNHANDLED_CRITICAL_CRL_EXTENSION,
        X509_V_ERR_INVALID_NON_CA,
        X509_V_ERR_PROXY_PATH_LENGTH_EXCEEDED,
        X509_V_ERR_KEYUSAGE_NO_DIGITAL_SIGNATURE,
        X509_V_ERR_PROXY_CERTIFICATES_NOT_ALLOWED,
        X509_V_ERR_INVALID_EXTENSION,
        X509_V_ERR_INVALID_POLICY_EXTENSION,
        X509_V_ERR_NO_EXPLICIT_POLICY,
        X509_V_ERR_DIFFERENT_CRL_SCOPE,
        X509_V_ERR_UNSUPPORTED_EXTENSION_FEATURE,
        X509_V_ERR_UNNESTED_RESOURCE,
        X509_V_ERR_PERMITTED_VIOLATION,
        X509_V_ERR_EXCLUDED_VIOLATION,
        X509_V_ERR_SUBTREE_MINMAX,
        X509_V_ERR_APPLICATION_VERIFICATION,
        X509_V_ERR_UNSUPPORTED_CONSTRAINT_TYPE,
        X509_V_ERR_UNSUPPORTED_CONSTRAINT_SYNTAX,
        X509_V_ERR_UNSUPPORTED_NAME_SYNTAX,
        X509_V_ERR_CRL_PATH_VALIDATION_ERROR,
        X509_V_ERR_PATH_LOOP,
        X509_V_ERR_SUITE_B_INVALID_VERSION,
        X509_V_ERR_SUITE_B_INVALID_ALGORITHM,
        X509_V_ERR_SUITE_B_INVALID_CURVE,
        X509_V_ERR_SUITE_B_INVALID_SIGNATURE_ALGORITHM,
        X509_V_ERR_SUITE_B_LOS_NOT_ALLOWED,
        X509_V_ERR_SUITE_B_CANNOT_SIGN_P_384_WITH_P_256,
        X509_V_ERR_HOSTNAME_MISMATCH,
        X509_V_ERR_EMAIL_MISMATCH,
        X509_V_ERR_IP_ADDRESS_MISMATCH,
        X509_V_ERR_DANE_NO_MATCH,
    ];

    internal static bool IsValid(int errorCode)
    {
        return Errors.Contains(errorCode);
    }

    public abstract int Verify(IntPtr ssl, byte[][] x509, string authAlgorithm);
}
