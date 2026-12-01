/*
 * Copyright 2026 The Netty Project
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
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;

namespace Netty.NET.Common.Tests.Concurrent;

[Collection("Global executor")]
public class ImmediateEventExecutorTest
{
    [Fact]
    public void TestTerminationFutureFailureDoesNotFillInStackTrace()
    {
        Exception cause = ImmediateEventExecutor.INSTANCE.TerminationFuture().Exception.InnerException;
        Assert.IsAssignableFrom<NotSupportedException>(cause);

        string before = cause.StackTrace;
        Assert.NotNull(before);
        string[] frames = Array.FindAll(before.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
            line => line.TrimStart().StartsWith("at ", StringComparison.Ordinal));
        Assert.Single(frames);
        Assert.Equal("at " + typeof(ImmediateEventExecutor).FullName + ".terminationFuture(Unknown Source)", frames[0].Trim());

        Assert.Same(cause, Assert.ThrowsAny<NotSupportedException>(() =>
        {
            throw cause;
        }));
        Assert.Equal(before, cause.StackTrace);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AwaitingTerminationFailureDoesNotKeepCallerContextAlive(bool useGlobalExecutor)
    {
        IEventExecutor executor = useGlobalExecutor ? GlobalEventExecutor.INSTANCE : ImmediateEventExecutor.INSTANCE;
        WeakReference context = ObserveFailureFromCollectibleContext(executor);

        for (int i = 0; i < 12 && context.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(context.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ObserveFailureFromCollectibleContext(IEventExecutor executor)
    {
        var context = new AssemblyLoadContext("Executor termination failure probe", isCollectible: true);
        Type observerType = typeof(TerminationFailureObserver);

        try
        {
            var assembly = context.LoadFromAssemblyPath(observerType.Assembly.Location);
            Type observer = assembly.GetType(observerType.FullName, throwOnError: true);
            observer.GetMethod(nameof(TerminationFailureObserver.Observe)).Invoke(null, new object[] { executor.TerminationFuture() });

            return new WeakReference(context, trackResurrection: true);
        }
        finally
        {
            context.Unload();
        }
    }

    public static class TerminationFailureObserver
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Observe(Task failure)
        {
            try
            {
                failure.GetAwaiter().GetResult();
            }
            catch (NotSupportedException)
            {
                return;
            }

            throw new InvalidOperationException("Termination should fail.");
        }
    }
}
