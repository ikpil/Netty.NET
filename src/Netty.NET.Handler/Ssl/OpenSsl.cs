/*
 * Copyright 2014 The Netty Project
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
using System.Collections.ObjectModel;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

/// <summary>Availability and capabilities of the native OpenSSL binding.</summary>
public static class OpenSsl
{
    private static readonly string[] DefaultNamedGroups = ["x25519", "secp256r1", "secp384r1", "secp521r1"];
    internal static readonly string[] NamedGroups;
    private static readonly Exception Cause;
    private static readonly bool Tlsv13Supported;
    private static readonly ISet<string> OpenSslCiphers;
    private static readonly ISet<string> JavaCiphers;
    internal static readonly IList<string> DefaultCiphers;

    static OpenSsl()
    {
        Cause = InitializeTcNative();
        NamedGroups = DefaultNamedGroups;
        var native = new HashSet<string>();
        var java = new HashSet<string>();
        var defaults = new List<string>();
        if (Cause == null)
        {
            Tlsv13Supported = ProbeCiphers(native, out NamedGroups);
            foreach (string cipher in native)
            {
                if (SslUtils.IsTLSv13Cipher(cipher))
                {
                    java.Add(cipher);
                    continue;
                }

                string tls = CipherSuiteConverter.ToJava(cipher, "TLS");
                string ssl = CipherSuiteConverter.ToJava(cipher, "SSL");
                if (tls != null)
                {
                    java.Add(tls);
                }

                if (ssl != null)
                {
                    java.Add(ssl);
                }
            }

            SslUtils.AddIfSupported(java, defaults, SslUtils.DEFAULT_CIPHER_SUITES);
            SslUtils.AddIfSupported(java, defaults, SslUtils.TLSV13_CIPHER_SUITES);
            SslUtils.UseFallbackCiphersIfDefaultIsEmpty(defaults, java);
        }

        OpenSslCiphers = new ReadOnlySet<string>(native);
        JavaCiphers = new ReadOnlySet<string>(java);
        DefaultCiphers = defaults.AsReadOnly();
    }

    private static Exception InitializeTcNative()
    {
        if (SystemPropertyUtil.GetBoolean("io.netty.handler.ssl.noOpenSsl", false))
        {
            return new NotSupportedException("OpenSSL was explicitly disabled with io.netty.handler.ssl.noOpenSsl=true");
        }

        try
        {
            if (!LibCrypto.IsLoaded() || !LibSsl.IsLoaded())
            {
                return new DllNotFoundException("OpenSSL 3 libcrypto and libssl are required.");
            }

            string engine = SystemPropertyUtil.Get("io.netty.handler.ssl.openssl.engine");
            if (engine != null)
            {
                return new NotSupportedException("Custom OpenSSL engines are not supported by this binding.");
            }

            if (LibSsl.Functions.OPENSSL_init_ssl(0, IntPtr.Zero) != 1)
            {
                return new InvalidOperationException(SSL.GetLastError());
            }

            _ = SSL.Version();
            return null;
        }
        catch (Exception cause)
        {
            return cause;
        }
    }

    private static string[] SupportedGroups(SSLContext ctx, string[] groups)
    {
        var supported = new List<string>();
        foreach (string group in groups)
        {
            string converted = GroupsConverter.ToOpenSsl(group);
            if (!SSLContext.SetCurvesList(ctx, converted))
            {
                SSL.ClearError();
            }
            else if (!supported.Contains(converted))
            {
                supported.Add(converted);
            }
        }

        return supported.ToArray();
    }

    private static bool ProbeCiphers(ISet<string> native, out string[] groups)
    {
        groups = DefaultNamedGroups;
        bool tlsv13 = false;
        try
        {
            using var ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
            groups = SupportedGroups(ctx, DefaultNamedGroups);
            string configured = SystemPropertyUtil.Get("jdk.tls.namedGroups");
            if (configured != null)
            {
                var supported = SupportedGroups(ctx, configured.Split(','));
                if (supported.Length > 0)
                {
                    groups = supported;
                }
            }

            if (SslUtils.IsTLSv13SupportedByJDK())
            {
                var names = new List<string>();
                foreach (string cipher in SslUtils.TLSV13_CIPHERS)
                {
                    string converted = CipherSuiteConverter.ToOpenSsl(cipher, false);
                    if (converted != null)
                    {
                        names.Add(converted);
                    }
                }

                try
                {
                    tlsv13 = SSLContext.SetCipherSuite(ctx, string.Join(":", names), true);
                }
                catch (InvalidOperationException)
                {
                    SSL.ClearError();
                }
            }

            SSLContext.SetCipherSuite(ctx, "ALL", false);
            using var ssl = SSL.NewSSL(ctx, true);
            foreach (string cipher in SSL.GetCiphers(ssl) ?? Array.Empty<string>())
            {
                if (!string.IsNullOrEmpty(cipher) && (tlsv13 || !SslUtils.IsTLSv13Cipher(cipher)))
                {
                    native.Add(cipher);
                }
            }
        }
        catch (InvalidOperationException)
        {
            SSL.ClearError();
        }

        return tlsv13;
    }

    public static bool IsAvailable()
    {
        return Cause == null;
    }

    public static void EnsureAvailability()
    {
        if (Cause != null)
        {
            throw new DllNotFoundException("failed to load the required native library", Cause);
        }
    }

    public static Exception UnavailabilityCause()
    {
        return Cause;
    }

    public static int Version()
    {
        return IsAvailable() ? SSL.Version() : -1;
    }

    public static string VersionString()
    {
        return IsAvailable() ? SSL.VersionString() : null;
    }

    internal static bool IsTlsv13Supported()
    {
        return Tlsv13Supported;
    }

    public static ISet<string> AvailableOpenSslCipherSuites()
    {
        return OpenSslCiphers;
    }

    public static ISet<string> AvailableJavaCipherSuites()
    {
        return JavaCiphers;
    }

    public static bool IsCipherSuiteAvailable(string cipherSuite)
    {
        return OpenSslCiphers.Contains(CipherSuiteConverter.ToOpenSsl(cipherSuite, false) ?? cipherSuite);
    }
}
