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
using System.IO;

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringIoEvent : IIoEvent
{
    private byte _opcode;
    private int _res;
    private int _flags;
    private long _userData;
    private UnmanagedMemoryStream _extraCqeData;

    public IoUringIoEvent(int res, int flags, byte opcode, long userData)
    {
        Update(res, flags, opcode, userData, null);
    }

    internal void Update(int res, int flags, byte opcode, long userData, UnmanagedMemoryStream extraCqeData)
    {
        _res = res;
        _flags = flags;
        _opcode = opcode;
        _userData = userData;
        _extraCqeData = extraCqeData;
    }

    public int Res()
    {
        return _res;
    }

    public int Flags()
    {
        return _flags;
    }

    public byte Opcode()
    {
        return _opcode;
    }

    public long UserData()
    {
        return _userData;
    }

    public UnmanagedMemoryStream ExtraCqeData()
    {
        return _extraCqeData;
    }

    public override string ToString()
    {
        return FormattableString.Invariant($"IOUringIoEvent{{opcode={_opcode}, res={_res}, flags={_flags}, userData={_userData}}}");
    }
}
