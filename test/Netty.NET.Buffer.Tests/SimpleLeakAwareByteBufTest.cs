/*
 * Copyright 2016 The Netty Project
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
using System.Runtime.CompilerServices;
using System.Text;
using Netty.NET.Common;
using Netty.NET.Common.Internal;

namespace Netty.NET.Buffer.Tests;

public class SimpleLeakAwareByteBufTest : BigEndianHeapByteBufTest
{
    private readonly Type clazz;
    private readonly Queue<NoopResourceLeakTracker<ByteBuf>> trackers = new Queue<NoopResourceLeakTracker<ByteBuf>>();

    public SimpleLeakAwareByteBufTest()
    {
        clazz = LeakClass();
        trackers.Clear();
    }

    protected sealed override ByteBuf NewBuffer(int capacity, int maxCapacity)
    {
        return Wrap(base.NewBuffer(capacity, maxCapacity));
    }

    private ByteBuf Wrap(ByteBuf buffer)
    {
        NoopResourceLeakTracker<ByteBuf> tracker = new NoopResourceLeakTracker<ByteBuf>();
        ByteBuf leakAwareBuf = Wrap(buffer, tracker);
        trackers.Enqueue(tracker);
        return leakAwareBuf;
    }

    private protected virtual SimpleLeakAwareByteBuf Wrap(ByteBuf buffer, IResourceLeakTracker<ByteBuf> tracker)
    {
        return new SimpleLeakAwareByteBuf(buffer, tracker);
    }

    public override void Dispose()
    {
        base.Dispose();

        for (;;)
        {
            if (!trackers.TryDequeue(out NoopResourceLeakTracker<ByteBuf> tracker))
            {
                break;
            }

            Assert.True(tracker.Get());
        }
    }

    protected virtual Type LeakClass()
    {
        return typeof(SimpleLeakAwareByteBuf);
    }

    [Fact]
    public void TestWrapSlice()
    {
        AssertWrapped(NewBuffer(8).Slice());
    }

    [Fact]
    public void TestWrapSlice2()
    {
        AssertWrapped(NewBuffer(8).Slice(0, 1));
    }

    [Fact]
    public void TestWrapReadSlice()
    {
        ByteBuf buffer = NewBuffer(8);
        if (buffer.IsReadable())
        {
            AssertWrapped(buffer.ReadSlice(1));
        }
        else
        {
            Assert.True(buffer.Release());
        }
    }

    [Fact]
    public void TestWrapRetainedSlice()
    {
        ByteBuf buffer = NewBuffer(8);
        AssertWrapped(buffer.RetainedSlice());
        Assert.True(buffer.Release());
    }

    [Fact]
    public void TestWrapRetainedSlice2()
    {
        ByteBuf buffer = NewBuffer(8);
        if (buffer.IsReadable())
        {
            AssertWrapped(buffer.RetainedSlice(0, 1));
        }

        Assert.True(buffer.Release());
    }

    [Fact]
    public void TestWrapReadRetainedSlice()
    {
        ByteBuf buffer = NewBuffer(8);
        if (buffer.IsReadable())
        {
            AssertWrapped(buffer.ReadRetainedSlice(1));
        }

        Assert.True(buffer.Release());
    }

    [Fact]
    public void TestWrapDuplicate()
    {
        AssertWrapped(NewBuffer(8).Duplicate());
    }

    [Fact]
    public void TestWrapRetainedDuplicate()
    {
        ByteBuf buffer = NewBuffer(8);
        AssertWrapped(buffer.RetainedDuplicate());
        Assert.True(buffer.Release());
    }

    [Fact]
    public void TestWrapReadOnly()
    {
        AssertWrapped(NewBuffer(8).AsReadOnly());
    }

    protected void AssertWrapped(ByteBuf buf)
    {
        try
        {
            Assert.Same(clazz, buf.GetType());
        }
        finally
        {
            buf.Release();
        }
    }

    public enum ReleaseMechanism
    {
        RELEASE, RELEASE_COUNTED
    }

    public static IEnumerable<object[]> ReleaseMechanisms()
    {
        foreach (ReleaseMechanism mechanism in Enum.GetValues<ReleaseMechanism>())
        {
            yield return [mechanism];
        }
    }

    [Theory]
    [MemberData(nameof(ReleaseMechanisms))]
    public void MustAddStackTraceForOriginalCloseMethodOnDoubleFree(ReleaseMechanism mechanism)
    {
        int trackEveryBuffer = 1;
        ResourceLeakDetector<ByteBuf> detector = new ResourceLeakDetector<ByteBuf>(typeof(ByteBuf), trackEveryBuffer);
        ByteBuf origin = Unpooled.Buffer();
        ByteBuf buf = Wrap(origin, detector.Track(origin));
        OriginalCloseCall(buf, mechanism);
        Assert.False(ByteBufUtil.IsAccessible(buf));
        IllegalReferenceCountException irce = Assert.Throws<IllegalReferenceCountException>(() => buf.Release());
        Assert.Contains(nameof(OriginalCloseCall), StackTraceOf(irce));
    }

    private static string StackTraceOf(Exception exception)
    {
        StringBuilder text = new StringBuilder(exception.ToString());

        foreach (Exception suppressed in ThrowableUtil.GetSuppressed(exception))
        {
            text.Append(Environment.NewLine).Append("Suppressed: ").Append(StackTraceOf(suppressed));
        }

        return text.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OriginalCloseCall(ByteBuf buf, ReleaseMechanism mechanism)
    {
        switch (mechanism)
        {
            case ReleaseMechanism.RELEASE:
                buf.Release();
                break;
            case ReleaseMechanism.RELEASE_COUNTED:
                buf.Release(1);
                break;
            default:
                Assert.Fail("Unknown release mechanism: " + mechanism);
                break;
        }
    }
}
