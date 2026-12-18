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

using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class UserDataTest
{
    [Fact]
    public void TestUserData()
    {
        // Packed userdata uses positive registration ids so bit 63 stays clear.
        foreach (int fd in new int[] { 1, 10, short.MaxValue, int.MaxValue })
        {
            for (byte op = 0; op < 20; op++)
            {
                for (int data = short.MinValue; data <= short.MaxValue; data++)
                {
                    short expectedData = (short)data;
                    long udata = UserData.Encode(fd, op, expectedData);
                    Assert.True(udata >= 0);
                    Assert.Equal(fd, UserData.DecodeId(udata));
                    Assert.Equal(op, UserData.DecodeOp(udata));
                    Assert.Equal(expectedData, UserData.DecodeData(udata));
                }
            }
        }
    }
}
