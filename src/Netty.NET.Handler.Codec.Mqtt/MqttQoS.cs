/*
 * Copyright 2014 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version 2.0 (the
 * "License"); you may not use this file except in compliance with the License. You may obtain a
 * copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed under the License
 * is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express
 * or implied. See the License for the specific language governing permissions and limitations under
 * the License.
 */

using System;
using System.Globalization;

namespace Netty.NET.Handler.Codec.Mqtt;

public sealed class MqttQoS
{
    public static readonly MqttQoS AT_MOST_ONCE = new MqttQoS(nameof(AT_MOST_ONCE), 0);
    public static readonly MqttQoS AT_LEAST_ONCE = new MqttQoS(nameof(AT_LEAST_ONCE), 1);
    public static readonly MqttQoS EXACTLY_ONCE = new MqttQoS(nameof(EXACTLY_ONCE), 2);
    public static readonly MqttQoS FAILURE = new MqttQoS(nameof(FAILURE), 0x80);

    private readonly int value;
    private readonly string name;

    private MqttQoS(string name, int value)
    {
        this.name = name;
        this.value = value;
    }

    public int Value()
    {
        return value;
    }

    public static MqttQoS ValueOf(int value)
    {
        switch (value)
        {
        case 0:
            return AT_MOST_ONCE;
        case 1:
            return AT_LEAST_ONCE;
        case 2:
            return EXACTLY_ONCE;
        case 0x80:
            return FAILURE;
        default:
            throw new ArgumentException("invalid QoS: " + value.ToString(CultureInfo.InvariantCulture));
        }
    }

    public string Name()
    {
        return name;
    }

    public static MqttQoS[] Values()
    {
        return new[] { AT_MOST_ONCE, AT_LEAST_ONCE, EXACTLY_ONCE, FAILURE };
    }

    public override string ToString()
    {
        return name;
    }
}
