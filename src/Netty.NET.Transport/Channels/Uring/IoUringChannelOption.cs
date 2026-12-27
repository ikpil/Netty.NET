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

namespace Netty.NET.Transport.Channels.Uring;

internal static class IoUringChannelOption
{
    internal static readonly ChannelOption<int> MAX_DATAGRAM_PAYLOAD_SIZE =
            ChannelOption.ValueOf<int>(typeof(IoUringChannelOption), nameof(MAX_DATAGRAM_PAYLOAD_SIZE));

    internal static readonly ChannelOption<short> IO_URING_BUFFER_GROUP_ID =
            ChannelOption.ValueOf<short>(typeof(IoUringChannelOption), nameof(IO_URING_BUFFER_GROUP_ID));

    internal static readonly ChannelOption<int> IO_URING_WRITE_ZERO_COPY_THRESHOLD =
            ChannelOption.ValueOf<int>(typeof(IoUringChannelOption), nameof(IO_URING_WRITE_ZERO_COPY_THRESHOLD));
}
