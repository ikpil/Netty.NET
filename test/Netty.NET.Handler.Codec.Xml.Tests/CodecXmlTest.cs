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

using System.Text;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Xml.Tests;

public class CodecXmlTest
{
    private const string Xml1 = "<?xml version=\"1.0\"?>" +
        "<!DOCTYPE employee SYSTEM \"employee.dtd\">" +
        "<?xml-stylesheet type=\"text/css\" href=\"netty.css\"?>" +
        "<?xml-test ?>" +
        "<employee xmlns:nettya=\"https://netty.io/netty/a\">" +
        "<nettya:id>&plusmn;1</nettya:id>\n" +
        "<name ";

    [Fact]
    public void TestDecoder()
    {
        var channel = new EmbeddedChannel(new XmlDecoder());

        try
        {
            Assert.True(channel.WriteInbound(Unpooled.CopiedBuffer(Xml1, Encoding.UTF8)));
            object msg = channel.ReadInbound();
            Assert.IsAssignableFrom<XmlDocumentStart>(msg);
        }
        finally
        {
            _ = channel.CloseAsync(CancellationToken.None);
        }
    }
}
