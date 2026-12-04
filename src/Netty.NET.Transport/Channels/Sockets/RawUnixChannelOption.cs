/*
 * Copyright 2022 The Netty Project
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

namespace Netty.NET.Transport.Channels.Sockets;

/// <summary>A native Unix socket option whose value is a fixed-length byte sequence.</summary>
public sealed class RawUnixChannelOption : GenericUnixChannelOption<Memory<byte>>
{
    private readonly int _length;

    public RawUnixChannelOption(string name, int level, int optname, int length) : base(name, level, optname)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        _length = length;
    }

    public int Length()
    {
        return _length;
    }

    public override void Validate(Memory<byte> value)
    {
        if (value.Length != _length)
        {
            throw new ArgumentException($"Expected {_length} bytes, but got {value.Length}.", nameof(value));
        }
    }
}
