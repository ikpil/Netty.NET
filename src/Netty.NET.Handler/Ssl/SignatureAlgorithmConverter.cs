/*
 * Copyright 2018 The Netty Project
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
using System.Text.RegularExpressions;

namespace Netty.NET.Handler.Ssl;

/**
 * Converts OpenSSL signature Algorithm names to
 * <a href="https://docs.oracle.com/javase/8/docs/technotes/guides/security/StandardNames.html#Signature">
 *     Java signature Algorithm names</a>.
 */
internal static class SignatureAlgorithmConverter
{

    private const string DOT = "[^\\n\\r\\u0085\\u2028\\u2029]";

    // OpenSSL has 3 different formats it uses at the moment we will match against all of these.
    // For example:
    //              ecdsa-with-SHA384
    //              hmacWithSHA384
    //              dsa_with_SHA224
    //
    // For more details see https://github.com/openssl/openssl/blob/OpenSSL_1_0_2p/crypto/objects/obj_dat.h
    //
    // BoringSSL uses a different format:
    // https://github.com/google/boringssl/blob/8525ff3/ssl/ssl_privkey.cc#L436
    //
    private static readonly Regex PATTERN = new Regex("\\A(?:" +
            // group 1 - 2
            "(?:(^[a-zA-Z]" + DOT + "+)With(" + DOT + "+)Encryption$)|" +
            // group 3 - 4
            "(?:(^[a-zA-Z]" + DOT + "+)(?:_with_|-with-|_pkcs1_|_pss_rsae_)(" + DOT + "+$))|" +
            // group 5 - 6
            "(?:(^[a-zA-Z]" + DOT + "+)_(" + DOT + "+$))" + ")\\z");

    /**
     * Converts an OpenSSL algorithm name to a Java algorithm name and return it,
     * or return {@code null} if the conversion failed because the format is not known.
     */
    internal static string ToJavaName(string opensslName)
    {
        if (opensslName == null)
        {
            return null;
        }
        // Match names reported by native TLS libraries before falling back to the regular expression.
        switch (opensslName)
        {
            case "ecdsa_sha256":
            case "ecdsa-with-SHA256":
                return "SHA256withECDSA";
            case "ecdsa_sha384":
            case "ecdsa-with-SHA384":
                return "SHA384withECDSA";
            case "ecdsa_sha512":
            case "ecdsa-with-SHA512":
                return "SHA512withECDSA";
            case "ecdsa-with-SHA224":
                return "SHA224withECDSA";
            case "ecdsa_sha1":
            case "ecdsa-with-SHA1":
                return "SHA1withECDSA";
            case "rsa_pss_rsae_sha256":
            case "rsa_pkcs1_sha256":
            case "sha256WithRSAEncryption":
                return "SHA256withRSA";
            case "rsa_pss_rsae_sha384":
            case "rsa_pkcs1_sha384":
            case "sha384WithRSAEncryption":
                return "SHA384withRSA";
            case "rsa_pss_rsae_sha512":
            case "rsa_pkcs1_sha512":
            case "sha512WithRSAEncryption":
                return "SHA512withRSA";
            case "sha224WithRSAEncryption":
                return "SHA224withRSA";
            case "rsa_pkcs1_sha1":
            case "sha1WithRSAEncryption":
                return "SHA1withRSA";
            case "dsa_with_SHA256":
                return "SHA256withDSA";
            case "rsassaPss":
            case "dsaEncryption":
            case "undefined":
                return null;
        }

        // EdDSA names carry no hash, so the pattern can't match them.
        if ("ed25519".Equals(opensslName, StringComparison.OrdinalIgnoreCase))
        {
            return "Ed25519";
        }
        if ("ed448".Equals(opensslName, StringComparison.OrdinalIgnoreCase))
        {
            return "Ed448";
        }

        return ToJavaNameWithPattern(opensslName);
    }

    internal static string ToJavaNameWithPattern(string opensslName)
    {
        Match matcher = PATTERN.Match(opensslName);
        if (matcher.Success)
        {
            string group1 = Group(matcher, 1);
            if (group1 != null)
            {
                return group1.ToUpperInvariant() + "with" + Group(matcher, 2).ToUpperInvariant();
            }
            if (Group(matcher, 3) != null)
            {
                return Group(matcher, 4).ToUpperInvariant() + "with" + Group(matcher, 3).ToUpperInvariant();
            }

            if (Group(matcher, 5) != null)
            {
                return Group(matcher, 6).ToUpperInvariant() + "with" + Group(matcher, 5).ToUpperInvariant();
            }
        }

        return null;
    }

    private static string Group(Match m, int group)
    {
        return m.Groups[group].Success ? m.Groups[group].Value : null;
    }
}
