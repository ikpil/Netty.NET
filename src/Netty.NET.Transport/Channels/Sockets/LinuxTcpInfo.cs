/*
 * Copyright 2015 The Netty Project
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

/// <summary>A snapshot of the Linux TCP_INFO fields through tcpi_total_retrans.</summary>
public sealed class LinuxTcpInfo
{
    private const int HeaderLength = 8;
    private const int FieldCount = 32;
    internal const int NativeLength = HeaderLength + (FieldCount - HeaderLength) * sizeof(uint);

    private readonly long[] _info = new long[FieldCount];

    internal void Update(ReadOnlySpan<byte> value)
    {
        // The window scales share one byte. The last header byte is outside the Netty field set.
        for (int i = 0; i < 6; i++)
        {
            _info[i] = value[i];
        }

        int scales = value[6];
        _info[6] = BitConverter.IsLittleEndian ? scales & 0xf : scales >> 4;
        _info[7] = BitConverter.IsLittleEndian ? scales >> 4 : scales & 0xf;

        for (int i = HeaderLength, offset = HeaderLength; i < FieldCount; i++, offset += sizeof(uint))
        {
            _info[i] = BitConverter.ToUInt32(value.Slice(offset, sizeof(uint)));
        }
    }

    public int State()
    {
        return (int) _info[0];
    }

    public int CaState()
    {
        return (int) _info[1];
    }

    public int Retransmits()
    {
        return (int) _info[2];
    }

    public int Probes()
    {
        return (int) _info[3];
    }

    public int Backoff()
    {
        return (int) _info[4];
    }

    public int Options()
    {
        return (int) _info[5];
    }

    public int SndWscale()
    {
        return (int) _info[6];
    }

    public int RcvWscale()
    {
        return (int) _info[7];
    }

    public long Rto()
    {
        return _info[8];
    }

    public long Ato()
    {
        return _info[9];
    }

    public long SndMss()
    {
        return _info[10];
    }

    public long RcvMss()
    {
        return _info[11];
    }

    public long Unacked()
    {
        return _info[12];
    }

    public long Sacked()
    {
        return _info[13];
    }

    public long Lost()
    {
        return _info[14];
    }

    public long Retrans()
    {
        return _info[15];
    }

    public long Fackets()
    {
        return _info[16];
    }

    public long LastDataSent()
    {
        return _info[17];
    }

    public long LastAckSent()
    {
        return _info[18];
    }

    public long LastDataRecv()
    {
        return _info[19];
    }

    public long LastAckRecv()
    {
        return _info[20];
    }

    public long Pmtu()
    {
        return _info[21];
    }

    public long RcvSsthresh()
    {
        return _info[22];
    }

    public long Rtt()
    {
        return _info[23];
    }

    public long Rttvar()
    {
        return _info[24];
    }

    public long SndSsthresh()
    {
        return _info[25];
    }

    public long SndCwnd()
    {
        return _info[26];
    }

    public long Advmss()
    {
        return _info[27];
    }

    public long Reordering()
    {
        return _info[28];
    }

    public long RcvRtt()
    {
        return _info[29];
    }

    public long RcvSpace()
    {
        return _info[30];
    }

    public long TotalRetrans()
    {
        return _info[31];
    }
}
