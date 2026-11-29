/*
 * Copyright 2014 The Netty Project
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

using System.Globalization;
using System.Text;
using Netty.NET.Common.Internal;

namespace Netty.NET.Handler.Codec.Mqtt;

/**
 * Mqtt version specific constant values used by multiple classes in mqtt-codec.
 */
public sealed class MqttVersion
{
    public static readonly MqttVersion MQTT_3_1 = new MqttVersion(nameof(MQTT_3_1), "MQIsdp", (byte) 3);
    public static readonly MqttVersion MQTT_3_1_1 = new MqttVersion(nameof(MQTT_3_1_1), "MQTT", (byte) 4);
    public static readonly MqttVersion MQTT_5 = new MqttVersion(nameof(MQTT_5), "MQTT", (byte) 5);

    private readonly string name;
    private readonly byte level;
    private readonly string constantName;

    private MqttVersion(string constantName, string protocolName, byte protocolLevel)
    {
        this.constantName = constantName;
        name = ObjectUtil.CheckNotNull(protocolName, "protocolName");
        level = protocolLevel;
    }

    public string ProtocolName()
    {
        return name;
    }

    public byte[] ProtocolNameBytes()
    {
        return Encoding.UTF8.GetBytes(name);
    }

    public byte ProtocolLevel()
    {
        return level;
    }

    public static MqttVersion FromProtocolNameAndLevel(string protocolName, byte protocolLevel)
    {
        MqttVersion mv;

        switch (protocolLevel)
        {
        case 3:
            mv = MQTT_3_1;
            break;
        case 4:
            mv = MQTT_3_1_1;
            break;
        case 5:
            mv = MQTT_5;
            break;
        default:
            throw new MqttUnacceptableProtocolVersionException((protocolName ?? "null") + " is an unknown protocol name");
        }

        if (mv.name.Equals(protocolName))
        {
            return mv;
        }

        throw new MqttUnacceptableProtocolVersionException((protocolName ?? "null") + " and " +
                ((sbyte) protocolLevel).ToString(CultureInfo.InvariantCulture) + " don't match");
    }

    public string Name()
    {
        return constantName;
    }

    public static MqttVersion[] Values()
    {
        return new[] { MQTT_3_1, MQTT_3_1_1, MQTT_5 };
    }

    public override string ToString()
    {
        return constantName;
    }
}
