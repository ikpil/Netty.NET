using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Marshalling.Tests;

// Only the interoperability tests need a JDK and the upstream JBoss artifacts.
internal sealed class JBossMarshalling(string protocol, int version)
{
    private static readonly string[] Modules = ["jboss-marshalling", "jboss-marshalling-serial", "jboss-marshalling-river"];

    internal static void CheckSupported()
    {
        foreach (string module in Modules)
        {
            Assert.SkipUnless(File.Exists(Jar(module)), $"JBoss Marshalling 2.3.0 required: {Jar(module)}");
        }
    }

    private static string Jar(string module)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".m2", "repository", "org", "jboss", "marshalling", module,
            "2.3.0", module + "-2.3.0.jar");
    }

    internal IMarshaller CreateMarshaller()
    {
        return new StringMarshaller(this);
    }

    internal (string Value, int Next) Unmarshal(ByteBuf buffer)
    {
        using var output = new MemoryStream();
        Run("read", ByteBufUtil.GetBytes(buffer), output);
        output.Position = 0;
        using var reader = new StreamReader(output);
        string value = Encoding.UTF8.GetString(Convert.FromBase64String(reader.ReadLine()));
        return (value, int.Parse(reader.ReadLine(), CultureInfo.InvariantCulture));
    }

    private void Run(string operation, byte[] input, Stream output)
    {
        var start = new ProcessStartInfo("java")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-cp");
        start.ArgumentList.Add(string.Join(Path.PathSeparator, Array.ConvertAll(Modules, Jar)));
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "JBossMarshalling.java"));
        start.ArgumentList.Add(protocol);
        start.ArgumentList.Add(version.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(operation);

        using var process = Process.Start(start);
        var error = process.StandardError.ReadToEndAsync();
        using var result = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(result);
        process.StandardInput.BaseStream.Write(input);
        process.StandardInput.Close();
        if (!process.WaitForExit(30000))
        {
            process.Kill(true);
            throw new TimeoutException($"JBoss {protocol} {operation} timed out.");
        }

        copy.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(error.GetAwaiter().GetResult());
        }

        result.WriteTo(output);
    }

    private sealed class StringMarshaller(JBossMarshalling factory) : IMarshaller
    {
        private Stream _output;

        public void Start(Stream output)
        {
            _output = output;
        }

        public void WriteObject(object message)
        {
            factory.Run("write", Encoding.UTF8.GetBytes((string)message), _output);
        }

        public void Finish()
        {
            _output.Flush();
        }

        public void Close()
        {
            _output.Close();
        }
    }
}
