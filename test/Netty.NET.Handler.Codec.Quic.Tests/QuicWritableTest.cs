/*
 * Copyright 2020 The Netty Project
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

namespace Netty.NET.Handler.Codec.Quic.Tests;

// System.Net.Quic reads ahead and exposes no peer send credit. The channel's writability follows outbound buffer
// watermarks.
// First read
// Let's trigger the reads. This will ensure we will consume the data and the remote peer
// should be notified that it can write more data.
// Close the parent Datagram channel as well.
public class QuicWritableTest : AbstractQuicTest
{
}
