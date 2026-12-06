/*
 * Copyright 2024 The Netty Project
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
using System.Diagnostics;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Common.Tests.Internal.Logging;

[Collection("System properties")]
public class TraceSourceLoggerFactoryTest
{
    [Fact]
    public void TestLoggerFactoryResolution()
    {
        string category = "foo-" + Guid.NewGuid().ToString("N");
        List<string> messages = new();
        using MessageListener listener = new(messages);
        TraceSource source = null;
        SourceLevels previousLevel = SourceLevels.Off;

        // Configure the TraceSource created by the default factory for this category.
        TraceSource.Initializing += ConfigureSource;
        try
        {
            Assert.IsType<InternalDefaultLoggerFactory>(InternalLoggerFactory.GetDefaultFactory());
            IInternalLogger logger = InternalLoggerFactory.GetInstance(category);
            logger.Info("the-msg");
            Assert.Equal("the-msg", Assert.Single(messages));
        }
        finally
        {
            TraceSource.Initializing -= ConfigureSource;
            if (source != null)
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = previousLevel;
            }
        }

        void ConfigureSource(object sender, InitializingTraceSourceEventArgs args)
        {
            if (args.TraceSource.Name == category)
            {
                source = args.TraceSource;
                previousLevel = source.Switch.Level;
                source.Switch.Level = SourceLevels.Verbose;
                source.Listeners.Add(listener);
            }
        }
    }

    private sealed class MessageListener(List<string> messages) : TraceListener
    {
        public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id,
            string message)
        {
            messages.Add(message);
        }

        public override void Write(string message)
        {
        }

        public override void WriteLine(string message)
        {
        }
    }
}
