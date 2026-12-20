using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Marshalling.Tests;

// Only the interoperability tests need a JDK and the upstream JBoss artifacts.
internal sealed class JBossMarshalling(string protocol, int version)
{
    private static readonly string[] Modules = ["jboss-marshalling", "jboss-marshalling-serial", "jboss-marshalling-river"];
    private static readonly Lazy<string> ClassPath = new Lazy<string>(CompileHelper);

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

    internal IUnmarshaller CreateUnmarshaller()
    {
        return new StringUnmarshaller(this);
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

    private static string CompileHelper()
    {
        // Compile once per test host. Each operation still gets an independent JVM.
        string jars = string.Join(Path.PathSeparator, Array.ConvertAll(Modules, Jar));
        var classes = Directory.CreateTempSubdirectory("netty-jboss-");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                classes.Delete(true);
            }
            catch (IOException)
            {
                // The test host may be shutting down with a JVM still running.
            }
        };

        var start = new ProcessStartInfo("java")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "-m", "jdk.compiler/com.sun.tools.javac.Main", "-proc:none",
                "-cp", jars, "-d", classes.FullName,
                Path.Combine(AppContext.BaseDirectory, "JBossMarshalling.java")
            }
        };

        using var process = Process.Start(start);
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            process.Kill(true);
            throw new TimeoutException("Compiling JBossMarshalling.java timed out.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(error.GetAwaiter().GetResult());
        }

        return classes.FullName + Path.PathSeparator + jars;
    }

    private Process StartProcess(string operation)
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
        start.ArgumentList.Add(ClassPath.Value);
        start.ArgumentList.Add("JBossMarshalling");
        start.ArgumentList.Add(protocol);
        start.ArgumentList.Add(version.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(operation);

        return Process.Start(start);
    }

    private void Run(string operation, byte[] input, Stream output)
    {
        using var process = StartProcess(operation);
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

    private sealed class StringUnmarshaller(JBossMarshalling factory) : IUnmarshaller
    {
        private IByteInput _input;
        private Process _process;
        private Task<string> _error;

        public void Start(IByteInput input)
        {
            _input = input;
            _process = factory.StartProcess("decode");
            _error = _process.StandardError.ReadToEndAsync();
            Receive("started");
        }

        public object ReadObject()
        {
            string encoded = Receive("value");
            return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }

        public void Finish()
        {
            Receive("finished");
        }

        private string Receive(string expected)
        {
            while (true)
            {
                string line = _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30))
                    .GetAwaiter().GetResult();
                if (line == null)
                {
                    throw new InvalidOperationException(_error.GetAwaiter().GetResult());
                }

                string[] parts = line.Split(' ', 2);
                if (parts[0] == expected)
                {
                    return parts.Length == 2 ? parts[1] : null;
                }

                string response = parts[0] switch
                {
                    "available" => _input.Available().ToString(CultureInfo.InvariantCulture),
                    "read" => _input.Read().ToString(CultureInfo.InvariantCulture),
                    "bytes" => ReadBytes(int.Parse(parts[1], CultureInfo.InvariantCulture)),
                    "skip" => _input.Skip(long.Parse(parts[1], CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture),
                    _ => throw new InvalidDataException(line)
                };

                _process.StandardInput.WriteLine(response);
            }
        }

        private string ReadBytes(int length)
        {
            var bytes = new byte[length];
            int count = _input.Read(bytes);
            return count < 0 ? "-1" : Convert.ToBase64String(bytes, 0, count);
        }

        public void Close()
        {
            if (_process == null)
            {
                return;
            }

            // On replay the JVM is waiting for the rest of a read request.
            using Process process = _process;
            _process = null;
            _input = null;
            process.StandardInput.Close();
            if (!process.WaitForExit(5000))
            {
                process.Kill(true);
            }
        }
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
