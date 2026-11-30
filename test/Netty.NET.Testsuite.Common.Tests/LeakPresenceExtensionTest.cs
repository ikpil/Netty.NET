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
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Test;
using static Netty.NET.Common.Test.LeakPresenceExtension;

[assembly: TestFramework(typeof(LeakPresenceTestFramework))]

namespace Netty.NET.Common.Test;

public class LeakPresenceExtensionTest
{
    private static readonly ResourceLeakDetector<object> DETECTOR =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<object>(typeof(object));

    [Fact]
    public Task NestedClassLifecycleIsSupported()
    {
        return RunAsClass(async () =>
        {
            BeforeAll(typeof(OuterNestedTest), nameof(OuterNestedTest));
            ScopeWrapper outer = WithTransferableScope.SCOPE.Value;
            Assert.NotNull(outer);
            Assert.Same(typeof(OuterNestedTest), outer.owner);
            TrackAndClose();

            BeforeAll(typeof(OuterNestedTest.InnerTest), nameof(OuterNestedTest.InnerTest));
            Assert.Same(outer, WithTransferableScope.SCOPE.Value);
            TrackAndClose();
            await AfterAll(outer, typeof(OuterNestedTest.InnerTest));
            TrackAndClose();

            await AfterAll(outer, typeof(OuterNestedTest));
            Assert.Throws<LeakPresenceDetector.AllocationProhibitedException>(() => DETECTOR.Track(new object()));
        });
    }

    [Fact]
    public void ExplicitExtensionTestIsSkippedWhenLeakPresenceDetectionIsDisabled()
    {
        string previous = Environment.GetEnvironmentVariable(LEAK_PRESENCE_DETECTION_DISABLED_PROPERTY);
        Environment.SetEnvironmentVariable(LEAK_PRESENCE_DETECTION_DISABLED_PROPERTY, "true");

        try
        {
            Assert.False(EvaluateExecutionCondition(out string reason));
            Assert.Equal("Leak presence detection disabled by " + LEAK_PRESENCE_DETECTION_DISABLED_PROPERTY, reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LEAK_PRESENCE_DETECTION_DISABLED_PROPERTY, previous);
        }

        Assert.True(EvaluateExecutionCondition(out string enabled));
        Assert.Equal("Leak presence detection enabled", enabled);
    }

    [Fact]
    public Task InheritedTestClassExecutesParentAndChildTests()
    {
        return RunAsClass(async () =>
        {
            BeforeAll(typeof(InheritedChildTest), nameof(InheritedChildTest));
            ScopeWrapper scope = WithTransferableScope.SCOPE.Value;
            Assert.Same(typeof(InheritedChildTest), scope.owner);
            TrackAndClose();
            TrackAndClose();

            await AfterAll(scope, typeof(InheritedParentTest));
            TrackAndClose();
            await AfterAll(scope, typeof(InheritedChildTest));
            Assert.Throws<LeakPresenceDetector.AllocationProhibitedException>(() => DETECTOR.Track(new object()));
        });
    }

    [Fact]
    public async Task ClassScopeFlowsIntoTestsThreadsAndTasks()
    {
        Assert.IsType<WithTransferableScope<object>>(DETECTOR);
        ScopeWrapper scope = WithTransferableScope.SCOPE.Value;
        Assert.NotNull(scope);
        Assert.Same(typeof(LeakPresenceExtensionTest), scope.owner);
        Assert.False(scope.scope.HasOpenResources());

        IResourceLeakTracker<object> tracker = DETECTOR.Track(new object());
        Assert.True(scope.scope.HasOpenResources());
        Assert.True(tracker.Close(null));
        Assert.False(scope.scope.HasOpenResources());

        IResourceLeakTracker<object> threadTracker = null;
        Thread thread = new Thread(() => threadTracker = DETECTOR.Track(new object()));
        thread.Start();
        thread.Join();
        Assert.True(scope.scope.HasOpenResources());
        Assert.True(threadTracker.Close(null));

        IResourceLeakTracker<object> taskTracker = await Task.Run(() => DETECTOR.Track(new object()));
        Assert.True(scope.scope.HasOpenResources());
        Assert.True(taskTracker.Close(null));
        Assert.False(scope.scope.HasOpenResources());
    }

    // AfterAll waits for resources that close after the class finished (loop.shutdownGracefully without waiting), and
    // fails with the detector's message when one stays open.
    [Fact]
    public Task AfterAllWaitsForResourcesToClose()
    {
        return RunAsClass(async () =>
        {
            BeforeAll(typeof(InheritedParentTest), "Closing");
            ScopeWrapper scope = WithTransferableScope.SCOPE.Value;
            IResourceLeakTracker<object> tracker = DETECTOR.Track(new object());
            Task close = Task.Run(async () =>
            {
                await Task.Delay(300);
                tracker.Close(null);
            });
            long start = Stopwatch.GetTimestamp();
            await AfterAll(scope, typeof(InheritedParentTest));
            Assert.True(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(250));
            await close;
        });
    }

    [Fact]
    public Task AfterAllReportsALeak()
    {
        return RunAsClass(async () =>
        {
            BeforeAll(typeof(InheritedParentTest), "Leaky");
            ScopeWrapper scope = WithTransferableScope.SCOPE.Value;
            DETECTOR.Track(new object());
            InvalidOperationException leak = await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await AfterAll(scope, typeof(InheritedParentTest)));
            Assert.StartsWith("Possible memory leak detected for resource scope 'Leaky'. ", leak.Message);
        });
    }

    [Fact]
    public Task ResourceOutsideTestIsRejected()
    {
        return RunAsClass(() =>
        {
            NullReferenceException failure = Assert.Throws<NullReferenceException>(() => DETECTOR.Track(new object()));
            Assert.Equal("Resource created outside test?", failure.Message);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void SlowLeakDetectionIsOffWithThePresenceDetector()
    {
        Assert.False(DisabledForSlowLeakDetection.SlowLeakDetection);
    }

    private static Task RunAsClass(Func<Task> body)
    {
        return Task.Run(() =>
        {
            WithTransferableScope.SCOPE.Value = null;
            return body();
        });
    }

    private static void TrackAndClose()
    {
        Assert.True(DETECTOR.Track(new object()).Close(null));
    }

    public class OuterNestedTest
    {
        [Fact]
        public void OuterTest()
        {
        }

        public class InnerTest
        {
            [Fact]
            public void InnerTestMethod()
            {
            }
        }
    }

    public class InheritedParentTest
    {
        [Fact]
        public void ParentTest()
        {
        }
    }

    public class InheritedChildTest : InheritedParentTest
    {
        [Fact]
        public void ChildTest()
        {
        }
    }

    public class ExplicitExtensionTest
    {
        [Fact]
        public void Test()
        {
        }
    }
}
