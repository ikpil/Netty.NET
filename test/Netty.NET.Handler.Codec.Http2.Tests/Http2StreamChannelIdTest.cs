/*
 * Copyright 2020 The Netty Project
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
using System.Text.Json;
using System.Text.Json.Serialization;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class Http2StreamChannelIdTest
{

    private static readonly JsonSerializerOptions OPTIONS = NewOptions();

    [Fact]
    public void TestSerialization()
    {
        IChannelId normalInstance = new Http2StreamChannelId(DefaultChannelId.NewInstance(), 0);

        ByteBuf buf = Unpooled.Buffer();
        IOStream outStream = new ByteBufOutputStream(buf);

        try
        {
            JsonSerializer.Serialize(outStream, (Http2StreamChannelId) normalInstance, OPTIONS);
        }
        finally
        {
            outStream.Dispose();
        }

        IOStream inStream = new ByteBufInputStream(buf, true);
        IChannelId deserializedInstance;

        try
        {
            deserializedInstance = JsonSerializer.Deserialize<Http2StreamChannelId>(inStream, OPTIONS);
        }
        finally
        {
            inStream.Dispose();
        }

        Assert.Equal(normalInstance, deserializedInstance);
        Assert.Equal(normalInstance.GetHashCode(), deserializedInstance.GetHashCode());
        Assert.Equal(0, normalInstance.CompareTo(deserializedInstance));
        Assert.Equal(normalInstance.AsLongText(), deserializedInstance.AsLongText());
        Assert.Equal(normalInstance.AsShortText(), deserializedInstance.AsShortText());
    }

    private static JsonSerializerOptions NewOptions()
    {
        JsonSerializerOptions options = new JsonSerializerOptions();
        options.Converters.Add(new Http2StreamChannelIdConverter());
        return options;
    }

    private sealed class Http2StreamChannelIdConverter : JsonConverter<Http2StreamChannelId>
    {
        public override Http2StreamChannelId Read(ref Utf8JsonReader reader, Type typeToConvert,
                                                  JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("Expected an Http2StreamChannelId object.");
            }

            DefaultChannelId parentId = null;
            int? id = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string property = reader.GetString();
                reader.Read();

                if (property == "parentId")
                {
                    parentId = JsonSerializer.Deserialize<DefaultChannelId>(ref reader, options);
                }
                else if (property == "id")
                {
                    id = reader.GetInt32();
                }
                else
                {
                    throw new JsonException("Unexpected property " + property + ".");
                }
            }

            if (parentId == null || id == null)
            {
                throw new JsonException("Expected parentId and id.");
            }

            return new Http2StreamChannelId(parentId, id.Value);
        }

        public override void Write(Utf8JsonWriter writer, Http2StreamChannelId value, JsonSerializerOptions options)
        {
            string longText = value.AsLongText();
            string suffix = "/" + value.GetSequenceId().ToString(CultureInfo.InvariantCulture);
            writer.WriteStartObject();
            writer.WriteString("parentId", longText.Substring(0, longText.Length - suffix.Length));
            writer.WriteNumber("id", value.GetSequenceId());
            writer.WriteEndObject();
        }
    }
}
