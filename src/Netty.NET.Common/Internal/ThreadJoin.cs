using System;
using System.Diagnostics;
using System.Threading;

namespace Netty.NET.Common.Internal;

internal static class ThreadJoin
{
    private const int InterruptibleJoinSliceMilliseconds = 100;
    private static readonly bool UseInterruptibleJoinSlices = OperatingSystem.IsWindows() && Environment.Version.Major == 11;

    internal static bool Join(Thread thread, TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        if (thread == null)
        {
            return true;
        }

        bool infinite = timeout == Timeout.InfiniteTimeSpan;
        if (infinite && !UseInterruptibleJoinSlices)
        {
            thread.Join();
            return true;
        }

        // CLR Join(0) polls. Round a positive remainder up, and share one monotonic
        // budget across Int32-millisecond chunks without allocating a Stopwatch.
        long started = Stopwatch.GetTimestamp();
        long ticks = timeout.Ticks;
        int maxWait = UseInterruptibleJoinSlices ? InterruptibleJoinSliceMilliseconds : int.MaxValue;

        for (;;)
        {
            long elapsed = Stopwatch.GetElapsedTime(started).Ticks;
            if (UseInterruptibleJoinSlices && (infinite || elapsed < ticks))
            {
                if (thread.Join(0))
                {
                    return true;
                }

                // Windows .NET 11 Join can miss an interrupt pending when the wait begins.
                // Sleep(0) delivers it. Limit each Join to cover interrupts between the two calls.
                Thread.Sleep(0);
                elapsed = Stopwatch.GetElapsedTime(started).Ticks;
            }

            long remaining = infinite ? long.MaxValue : Math.Max(0, ticks - elapsed);
            int milliseconds = remaining == 0 ? 0 :
                (int)Math.Min(maxWait, 1 + (remaining - 1) / TimeSpan.TicksPerMillisecond);
            if (thread.Join(milliseconds))
            {
                return true;
            }

            if (!infinite && (remaining == 0 || Stopwatch.GetElapsedTime(started).Ticks >= ticks))
            {
                if (UseInterruptibleJoinSlices && milliseconds > 0)
                {
                    Thread.Sleep(0);
                }

                return !thread.IsAlive;
            }
        }
    }
}
