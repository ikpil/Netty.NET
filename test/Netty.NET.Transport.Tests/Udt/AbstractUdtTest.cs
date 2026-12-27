/*
 * Copyright 2013 The Netty Project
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
using Netty.NET.Transport.Channels.Udt.Nio;

namespace Netty.NET.Transport.Tests.Udt;

public abstract class AbstractUdtTest : IDisposable
{
    private readonly List<AbstractNioUdtChannel> _channels = new();

    protected static void AssumeConditions()
    {
        Assert.SkipUnless(SocketUdt.IsAvailable(), "Native UDT 4 provider unavailable.");
    }

    private protected IUdtChannel Track(IUdtChannel channel)
    {
        _channels.Add((AbstractNioUdtChannel)channel);
        return channel;
    }

    public void Dispose()
    {
        foreach (var channel in _channels)
        {
            channel.CloseForcibly();
        }

        GC.SuppressFinalize(this);
    }
}
