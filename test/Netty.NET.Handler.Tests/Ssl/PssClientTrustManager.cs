using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;

namespace Netty.NET.Handler.Tests.Ssl;

internal static class PssClientTrustManager
{
    internal static RemoteCertificateValidationCallback Create(FileInfo trustFile)
    {
        return (_, certificate, _, errors) =>
        {
            if (certificate == null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0)
            {
                return false;
            }

            // Use only the fixture CA. Never fall back to the system trust store.
            const string armHomebrew = "/opt/homebrew/opt/openssl@3/bin/openssl";
            const string intelHomebrew = "/usr/local/opt/openssl@3/bin/openssl";
            var start = new ProcessStartInfo
            {
                FileName = File.Exists(armHomebrew) ? armHomebrew : intelHomebrew,
                ArgumentList = { "verify", "-purpose", "sslclient", "-trusted", trustFile.FullName },
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            };

            using var process = Process.Start(start);
            using (var input = process.StandardInput)
            {
                input.WriteLine(PemEncoding.WriteString("CERTIFICATE", certificate.GetRawCertData()));
            }

            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return false;
            }

            return process.ExitCode == 0;
        };
    }
}
