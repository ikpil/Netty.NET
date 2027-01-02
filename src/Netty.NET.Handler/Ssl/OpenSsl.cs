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
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

/// <summary>Availability and capabilities of the native OpenSSL binding.</summary>
public static class OpenSsl
{
    internal static readonly string[] ExtraSupportedTls13Ciphers = LibCrypto.BoringSsl
        ? ["TLS_AES_128_GCM_SHA256", "TLS_AES_256_GCM_SHA384", "TLS_CHACHA20_POLY1305_SHA256"] : [];
    private static readonly string[] DefaultNamedGroups = ["x25519", "secp256r1", "secp384r1", "secp521r1"];
    internal static readonly string[] NamedGroups;
    private static readonly Exception Cause;
    private static readonly bool Tlsv13Supported;
    private static readonly bool KeyManagerFactorySupported;
    private static readonly HashSet<string> SupportedProtocols = new();
    private static readonly string[] ClientDefaultProtocols;
    private static readonly string[] ServerDefaultProtocols;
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
            Tlsv13Supported = ProbeCiphers(native, out NamedGroups, out KeyManagerFactorySupported);
            SupportedProtocols.Add("SSLv2Hello");
            if (DoesSupportProtocol(SSL.SSL_PROTOCOL_SSLV3, SSL.SSL_OP_NO_SSLV3))
            {
                SupportedProtocols.Add("SSLv3");
            }

            if (DoesSupportProtocol(SSL.SSL_PROTOCOL_TLSV1, SSL.SSL_OP_NO_TLSV1))
            {
                SupportedProtocols.Add("TLSv1");
            }

            if (DoesSupportProtocol(SSL.SSL_PROTOCOL_TLSV1_1, SSL.SSL_OP_NO_TLSV1_1))
            {
                SupportedProtocols.Add("TLSv1.1");
            }

            if (DoesSupportProtocol(SSL.SSL_PROTOCOL_TLSV1_2, SSL.SSL_OP_NO_TLSV1_2))
            {
                SupportedProtocols.Add(SslProtocols.TLS_v1_2);
            }

            if (Tlsv13Supported && DoesSupportProtocol(SSL.SSL_PROTOCOL_TLSV1_3, SSL.SSL_OP_NO_TLSV1_3))
            {
                SupportedProtocols.Add(SslProtocols.TLS_v1_3);
            }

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

        ClientDefaultProtocols = DefaultProtocols("jdk.tls.client.protocols");
        ServerDefaultProtocols = DefaultProtocols("jdk.tls.server.protocols");
        OpenSslCiphers = new ReadOnlySet<string>(native);
        JavaCiphers = new ReadOnlySet<string>(java);
        DefaultCiphers = defaults.AsReadOnly();
    }

    private static bool DoesSupportProtocol(int protocol, int opt)
    {
        if (opt == 0)
        {
            return false;
        }

        try
        {
            using var ctx = SSLContext.Make(protocol, SSL.SSL_MODE_COMBINED);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool IsProtocolSupported(string protocol)
    {
        return SupportedProtocols.Contains(protocol);
    }

    internal static string[] UnpackSupportedProtocols()
    {
        return [.. SupportedProtocols];
    }

    private static string[] DefaultProtocols(string property)
    {
        var names = SystemPropertyUtil.Get(property)?.Split(',', StringSplitOptions.TrimEntries)
            ?? [SslProtocols.TLS_v1_2, SslProtocols.TLS_v1_3];
        var protocols = new HashSet<string>(names);
        protocols.IntersectWith(SupportedProtocols);
        return [.. protocols];
    }

    internal static string[] DefaultProtocols(bool client)
    {
        return (string[])(client ? ClientDefaultProtocols : ServerDefaultProtocols).Clone();
    }

    internal static OpenSslEngineHandle Engine { get; private set; }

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
                return new DllNotFoundException(LibCrypto.BoringSsl
                    ? $"BoringSSL requires {LibCrypto.BoringSslLibrary ?? "a supported platform"} (ABI 1)."
                    : "OpenSSL 3 libcrypto and libssl are required.");
            }

            if (LibSsl.Functions.OPENSSL_init_ssl(0, IntPtr.Zero) != 1)
            {
                return new InvalidOperationException(SSL.GetLastError());
            }

            string engine = SystemPropertyUtil.Get("io.netty.handler.ssl.openssl.engine");
            if (engine != null)
            {
                Engine = OpenSslEngineHandle.Initialize(engine);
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

    private static bool ProbeCiphers(ISet<string> native, out string[] groups, out bool keyManagerFactory)
    {
        keyManagerFactory = false;
        groups = DefaultNamedGroups;
        bool tlsv13 = false;
        try
        {
            using var ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
            groups = SupportedGroups(ctx, LibCrypto.BoringSsl
                ? ["X25519MLKEM768", .. DefaultNamedGroups] : DefaultNamedGroups);
            string configured = SystemPropertyUtil.Get("jdk.tls.namedGroups");
            if (configured != null)
            {
                var supported = SupportedGroups(ctx, configured.Split(','));
                if (supported.Length > 0)
                {
                    groups = supported;
                }
            }

            // Netty checks the JDK because its key and trust managers depend on JSSE.
            // Our BoringSSL callbacks use X509Chain and AsymmetricAlgorithm independently of SslStream.
            if (LibCrypto.BoringSsl || SslUtils.IsTLSv13SupportedByJDK())
            {
                var names = new List<string>();
                foreach (string cipher in SslUtils.TLSV13_CIPHERS)
                {
                    string converted = CipherSuiteConverter.ToOpenSsl(cipher, LibCrypto.BoringSsl);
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

            if (LibCrypto.BoringSsl)
            {
                // BoringSSL omits TLS 1.3 from SSL_get_ciphers.
                native.UnionWith(ExtraSupportedTls13Ciphers);
                native.UnionWith(["AEAD-AES128-GCM-SHA256", "AEAD-AES256-GCM-SHA384", "AEAD-CHACHA20-POLY1305-SHA256"]);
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

            keyManagerFactory = ProbeKeyManagerFactory(ctx, ssl);
        }
        catch (InvalidOperationException)
        {
            SSL.ClearError();
        }

        return tlsv13;
    }

    private static bool ProbeKeyManagerFactory(SSLContext ctx, SSL.Connection ssl)
    {
        IntPtr certBio = IntPtr.Zero;
        IntPtr keyBio = IntPtr.Zero;
        try
        {
            SSLContext.SetCertificateCallback(ctx, null);
            var allocator = UnpooledByteBufAllocator.Default;
            certBio = ReferenceCountedOpenSslContext.ToBIO(allocator,
                PemX509Certificate.ValueOf(Encoding.ASCII.GetBytes(SslUtils.PROBING_CERT)));
            keyBio = ReferenceCountedOpenSslContext.ToBIO(allocator,
                PemPrivateKey.ValueOf(Encoding.ASCII.GetBytes(SslUtils.PROBING_KEY)));
            using var chain = SSL.ParseX509Chain(certBio);
            using var key = SSL.ParsePrivateKey(keyBio, null);
            SSL.SetKeyMaterial(ssl, chain, key);
            return true;
        }
        catch (InvalidOperationException)
        {
            SSL.ClearError();
            return false;
        }
        finally
        {
            SSL.FreeBIO(certBio);
            SSL.FreeBIO(keyBio);
        }
    }

    public static bool SupportsKeyManagerFactory()
    {
        return KeyManagerFactorySupported;
    }

    public static bool IsBoringSSL()
    {
        return IsAvailable() && LibCrypto.BoringSsl;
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

    public static bool IsAlpnSupported()
    {
        return Version() >= 0x10002000;
    }

    internal static bool IsSessionCacheSupported()
    {
        return Version() >= 0x10100000;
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

    internal static bool IsOptionSupported(SslContextOption option)
    {
        if (IsAvailable())
        {
            if (option == OpenSslContextOption.USE_TASKS || option == OpenSslContextOption.TMP_DH_KEYLENGTH)
            {
                return true;
            }

            if (IsBoringSSL())
            {
                return option == OpenSslContextOption.CERTIFICATE_COMPRESSION_ALGORITHMS ||
                       option == OpenSslContextOption.TLS_FALSE_START ||
                       option == OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES ||
                       ((option == OpenSslContextOption.PRIVATE_KEY_METHOD ||
                         option == OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD) &&
                        SSLContext.SupportsPrivateKeyMethod());
            }
        }

        return false;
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
        return OpenSslCiphers.Contains(CipherSuiteConverter.ToOpenSsl(cipherSuite, LibCrypto.BoringSsl) ?? cipherSuite);
    }
}
