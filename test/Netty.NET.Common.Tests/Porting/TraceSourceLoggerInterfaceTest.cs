using System;
using System.Collections.Generic;
using System.Diagnostics;
using Netty.NET.Common.Internal.Logging;
using Netty.NET.Common.Tests.Internal.Logging;

namespace Netty.NET.Common.Tests.Porting;

// Exercise the upstream abstract fixture against the CLR backend. JVM-specific
// backend tests remain separate entries in the manifest.
public class TraceSourceLoggerInterfaceTest : AbstractInternalLoggerTest<TraceSource>, IDisposable
{
    public TraceSourceLoggerInterfaceTest()
    {
        mockLog = new TraceSource(loggerName, SourceLevels.All);
        mockLog.Listeners.Clear();
        mockLog.Listeners.Add(new CapturingListener((level, message) =>
        {
            var events = GetResult<List<(TraceEventType Level, string Message)>>("events");
            if (events == null)
            {
                events = new();
                result["events"] = events;
            }

            events.Add((level, message));
        }));
        logger = new InternalDefaultLogger(loggerName, mockLog);
    }

    protected override void SetLevelEnable(InternalLogLevel level, bool enable)
    {
        var eventMask = (SourceLevels)GetTraceEventType(level);
        mockLog.Switch.Level = enable ? eventMask : SourceLevels.All & ~eventMask;
    }

    protected override void AssertResult(InternalLogLevel level, string format, Exception t, params object[] args)
    {
        base.AssertResult(level, format, t, args);
        var loggedEvent = Assert.Single(GetResult<List<(TraceEventType Level, string Message)>>("events"));
        Assert.Equal(GetTraceEventType(level), loggedEvent.Level);
        string message = format == null
            ? args.Length == 0 ? "Unexpected exception:" : (string)args[0]
            : MessageFormatter.ArrayFormat(format, args).GetMessage();

        if (t != null)
        {
            message += Environment.NewLine + t;
        }

        Assert.Equal(message, loggedEvent.Message);
    }

    [Fact]
    public void TestFormatMessage()
    {
        logger.Debug("{}", "debug");
        logger.Debug("{} {}", "debug1", "debug2");
        logger.Debug("{} {} {}", "debug1", "debug2", "debug3");

        logger.Error("{}", "error");
        logger.Error("{} {}", "error1", "error2");
        logger.Error("{} {} {}", "error1", "error2", "error3");

        logger.Info("{}", "info");
        logger.Info("{} {}", "info1", "info2");
        logger.Info("{} {} {}", "info1", "info2", "info3");

        logger.Trace("{}", "trace");
        logger.Trace("{} {}", "trace1", "trace2");
        logger.Trace("{} {} {}", "trace1", "trace2", "trace3");

        logger.Warn("{}", "warn");
        logger.Warn("{} {}", "warn1", "warn2");
        logger.Warn("{} {} {}", "warn1", "warn2", "warn3");

        Assert.Equal(new[]
        {
            (TraceEventType.Verbose, "debug"),
            (TraceEventType.Verbose, "debug1 debug2"),
            (TraceEventType.Verbose, "debug1 debug2 debug3"),
            (TraceEventType.Error, "error"),
            (TraceEventType.Error, "error1 error2"),
            (TraceEventType.Error, "error1 error2 error3"),
            (TraceEventType.Information, "info"),
            (TraceEventType.Information, "info1 info2"),
            (TraceEventType.Information, "info1 info2 info3"),
            (TraceEventType.Verbose, "trace"),
            (TraceEventType.Verbose, "trace1 trace2"),
            (TraceEventType.Verbose, "trace1 trace2 trace3"),
            (TraceEventType.Warning, "warn"),
            (TraceEventType.Warning, "warn1 warn2"),
            (TraceEventType.Warning, "warn1 warn2 warn3")
        }, GetResult<List<(TraceEventType Level, string Message)>>("events"));
    }

    public void Dispose()
    {
        mockLog.Close();
    }

    private static TraceEventType GetTraceEventType(InternalLogLevel level)
    {
        return level switch
        {
            InternalLogLevel.TRACE or InternalLogLevel.DEBUG => TraceEventType.Verbose,
            InternalLogLevel.INFO => TraceEventType.Information,
            InternalLogLevel.WARN => TraceEventType.Warning,
            _ => TraceEventType.Error
        };
    }

    private sealed class CapturingListener(Action<TraceEventType, string> capture) : TraceListener
    {
        public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id, string message)
        {
            capture(eventType, message);
        }

        public override void Write(string message)
        {
        }

        public override void WriteLine(string message)
        {
        }
    }
}
