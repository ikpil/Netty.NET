using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Netty.NET.Common;
using Netty.NET.Common.Concurrent;
using Netty.NET.Transport.Tests;

const string RequireNative = "--require-native";
const string PrintTickerOrigin = "--print-ticker-origin";
bool requireNative = args.Contains(RequireNative);
if (requireNative && RuntimeFeature.IsDynamicCodeSupported)
{
    throw new InvalidOperationException("This validation requires an actual NativeAOT executable.");
}

if (args.Contains(PrintTickerOrigin))
{
    Console.WriteLine(Ticker.SystemTicker().InitialNanoTime().ToString(CultureInfo.InvariantCulture));
    return;
}

if (requireNative)
{
    var startInfo = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true
    };
    startInfo.ArgumentList.Add(RequireNative);
    startInfo.ArgumentList.Add(PrintTickerOrigin);

    long beforeStart = SystemTimer.NanoTime();
    using Process child = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the ticker probe.");
    if (!child.WaitForExit(10_000))
    {
        child.Kill();
        throw new TimeoutException("The ticker probe did not exit.");
    }

    long afterExit = SystemTimer.NanoTime();
    if (child.ExitCode != 0)
    {
        throw new InvalidOperationException($"The ticker probe exited with code {child.ExitCode}.");
    }

    long origin = long.Parse(child.StandardOutput.ReadToEnd(), CultureInfo.InvariantCulture);
    if (unchecked(origin - beforeStart) < 0 || unchecked(afterExit - origin) < 0)
    {
        throw new InvalidOperationException("SystemTicker was not initialized during the NativeAOT process lifetime.");
    }

    Console.WriteLine("PASS native SystemTicker runtime initialization");
}

for (int scenario = 0; scenario < NativeAotContractScenarios.Count; scenario++)
{
    NativeAotContractScenarios.Run(scenario);
    Console.WriteLine($"PASS native pipeline scenario {scenario}");
}

Console.WriteLine($"Passed {NativeAotContractScenarios.Count} scenarios; dynamic code supported: {RuntimeFeature.IsDynamicCodeSupported}");

for (int scenario = 0; scenario < ChannelIdContractScenarios.Count; scenario++)
{
    ChannelIdContractScenarios.Run(scenario);
    Console.WriteLine($"PASS native identity scenario {scenario}");
}

Console.WriteLine($"Passed {ChannelIdContractScenarios.Count} identity scenarios; dynamic code supported: {RuntimeFeature.IsDynamicCodeSupported}");

for (int scenario = 0; scenario < NativeAotNetworkScenarios.Count; scenario++)
{
    NativeAotNetworkScenarios.Run(scenario);
    Console.WriteLine($"PASS native network scenario {scenario}");
}

Console.WriteLine($"Passed {NativeAotNetworkScenarios.Count} network scenarios; dynamic code supported: {RuntimeFeature.IsDynamicCodeSupported}");
