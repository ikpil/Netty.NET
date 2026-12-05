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
using System.Globalization;
using System.Text;

namespace Netty.NET.Transport.Channels.Sockets;

/// <summary>The process, user, and group IDs reported for a Unix domain socket peer.</summary>
public sealed class PeerCredentials
{
    private readonly int _pid;
    private readonly int _uid;
    private readonly int[] _gids;

    internal PeerCredentials(int pid, int uid, params int[] gids)
    {
        _pid = pid;
        _uid = uid;
        _gids = gids ?? Array.Empty<int>();
    }

    public int Pid()
    {
        return _pid;
    }

    public int Uid()
    {
        return _uid;
    }

    public int[] Gids()
    {
        return (int[])_gids.Clone();
    }

    public override string ToString()
    {
        var text = new StringBuilder(128);
        text.Append("UserCredentials[pid=").Append(_pid.ToString(CultureInfo.InvariantCulture))
            .Append("; uid=").Append(_uid.ToString(CultureInfo.InvariantCulture)).Append("; gids=[");

        if (_gids.Length > 0)
        {
            text.Append(_gids[0].ToString(CultureInfo.InvariantCulture));
            for (int i = 1; i < _gids.Length; i++)
            {
                text.Append(", ").Append(_gids[i].ToString(CultureInfo.InvariantCulture));
            }
        }

        return text.Append(']').ToString();
    }
}
