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

using System;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;

namespace Netty.NET.Handler.Codec.Xml.Tests;

/// <summary>Verifies XML events using the Woodstox XML schema validation sample from Studytrails.</summary>
public class XmlDecoderTest : IDisposable
{
    private const string Xml1 = "<?xml version=\"1.0\"?>" +
        "<!DOCTYPE employee SYSTEM \"employee.dtd\">" +
        "<?xml-stylesheet type=\"text/css\" href=\"netty.css\"?>" +
        "<?xml-test ?>" +
        "<employee xmlns:nettya=\"https://netty.io/netty/a\">" +
        "<nettya:id>&plusmn;1</nettya:id>\n" +
        "<name ";

    private const string Xml2 = "type=\"given\">Alba</name><![CDATA[ <some data &gt;/> ]]>" +
        "   <!-- namespaced --><nettyb:salary xmlns:nettyb=\"https://netty.io/netty/b\" nettyb:period=\"weekly\">" +
        "100</nettyb:salary><last/></employee>";

    private const string Xml3 = "<?xml version=\"1.1\" encoding=\"UTf-8\" standalone=\"yes\"?><netty></netty>";

    private const string Xml4 = "<netty></netty>";

    private readonly EmbeddedChannel _channel = new EmbeddedChannel(new XmlDecoder());

    public void Dispose()
    {
        _channel.Finish();
    }

    /**
     * This test feeds basic XML and verifies the resulting messages
     */
    [Fact]
    public void ShouldDecodeRequestWithSimpleXml()
    {
        object temp;

        Write(Xml1);

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlDocumentStart>(temp);
        Assert.Equal("1.0", ((XmlDocumentStart)temp).Version());
        Assert.Equal("UTF-8", ((XmlDocumentStart)temp).Encoding());
        Assert.False(((XmlDocumentStart)temp).Standalone());
        Assert.Null(((XmlDocumentStart)temp).EncodingScheme());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlDTD>(temp);
        Assert.Equal("employee.dtd", ((XmlDTD)temp).Text());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlProcessingInstruction>(temp);
        Assert.Equal("xml-stylesheet", ((XmlProcessingInstruction)temp).Target());
        Assert.Equal("type=\"text/css\" href=\"netty.css\"", ((XmlProcessingInstruction)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlProcessingInstruction>(temp);
        Assert.Equal("xml-test", ((XmlProcessingInstruction)temp).Target());
        Assert.Equal("", ((XmlProcessingInstruction)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("employee", ((XmlElementStart)temp).Name());
        Assert.Equal("", ((XmlElementStart)temp).Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Namespace());
        Assert.Empty(((XmlElementStart)temp).Attributes());
        Assert.Single(((XmlElementStart)temp).Namespaces());
        Assert.Equal("nettya", ((XmlElementStart)temp).Namespaces()[0].Prefix());
        Assert.Equal("https://netty.io/netty/a", ((XmlElementStart)temp).Namespaces()[0].Uri());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("id", ((XmlElementStart)temp).Name());
        Assert.Equal("nettya", ((XmlElementStart)temp).Prefix());
        Assert.Equal("https://netty.io/netty/a", ((XmlElementStart)temp).Namespace());
        Assert.Empty(((XmlElementStart)temp).Attributes());
        Assert.Empty(((XmlElementStart)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlEntityReference>(temp);
        Assert.Equal("plusmn", ((XmlEntityReference)temp).Name());
        Assert.Equal("", ((XmlEntityReference)temp).Text());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCharacters>(temp);
        Assert.Equal("1", ((XmlCharacters)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("id", ((XmlElementEnd)temp).Name());
        Assert.Equal("nettya", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("https://netty.io/netty/a", ((XmlElementEnd)temp).Namespace());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCharacters>(temp);
        Assert.Equal("\n", ((XmlCharacters)temp).Data());

        temp = _channel.ReadInbound();
        Assert.Null(temp);

        Write(Xml2);

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("name", ((XmlElementStart)temp).Name());
        Assert.Equal("", ((XmlElementStart)temp).Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Namespace());
        Assert.Single(((XmlElementStart)temp).Attributes());
        Assert.Equal("type", ((XmlElementStart)temp).Attributes()[0].Name());
        Assert.Equal("given", ((XmlElementStart)temp).Attributes()[0].Value());
        Assert.Equal("", ((XmlElementStart)temp).Attributes()[0].Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Attributes()[0].Namespace());
        Assert.Empty(((XmlElementStart)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCharacters>(temp);
        Assert.Equal("Alba", ((XmlCharacters)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("name", ((XmlElementEnd)temp).Name());
        Assert.Equal("", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("", ((XmlElementEnd)temp).Namespace());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCdata>(temp);
        Assert.Equal(" <some data &gt;/> ", ((XmlCdata)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCharacters>(temp);
        Assert.Equal("   ", ((XmlCharacters)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlComment>(temp);
        Assert.Equal(" namespaced ", ((XmlComment)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("salary", ((XmlElementStart)temp).Name());
        Assert.Equal("nettyb", ((XmlElementStart)temp).Prefix());
        Assert.Equal("https://netty.io/netty/b", ((XmlElementStart)temp).Namespace());
        Assert.Single(((XmlElementStart)temp).Attributes());
        Assert.Equal("period", ((XmlElementStart)temp).Attributes()[0].Name());
        Assert.Equal("weekly", ((XmlElementStart)temp).Attributes()[0].Value());
        Assert.Equal("nettyb", ((XmlElementStart)temp).Attributes()[0].Prefix());
        Assert.Equal("https://netty.io/netty/b", ((XmlElementStart)temp).Attributes()[0].Namespace());
        Assert.Single(((XmlElementStart)temp).Namespaces());
        Assert.Equal("nettyb", ((XmlElementStart)temp).Namespaces()[0].Prefix());
        Assert.Equal("https://netty.io/netty/b", ((XmlElementStart)temp).Namespaces()[0].Uri());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlCharacters>(temp);
        Assert.Equal("100", ((XmlCharacters)temp).Data());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("salary", ((XmlElementEnd)temp).Name());
        Assert.Equal("nettyb", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("https://netty.io/netty/b", ((XmlElementEnd)temp).Namespace());
        Assert.Single(((XmlElementEnd)temp).Namespaces());
        Assert.Equal("nettyb", ((XmlElementEnd)temp).Namespaces()[0].Prefix());
        Assert.Equal("https://netty.io/netty/b", ((XmlElementEnd)temp).Namespaces()[0].Uri());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("last", ((XmlElementStart)temp).Name());
        Assert.Equal("", ((XmlElementStart)temp).Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Namespace());
        Assert.Empty(((XmlElementStart)temp).Attributes());
        Assert.Empty(((XmlElementStart)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("last", ((XmlElementEnd)temp).Name());
        Assert.Equal("", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("", ((XmlElementEnd)temp).Namespace());
        Assert.Empty(((XmlElementEnd)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("employee", ((XmlElementEnd)temp).Name());
        Assert.Equal("", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("", ((XmlElementEnd)temp).Namespace());
        Assert.Single(((XmlElementEnd)temp).Namespaces());
        Assert.Equal("nettya", ((XmlElementEnd)temp).Namespaces()[0].Prefix());
        Assert.Equal("https://netty.io/netty/a", ((XmlElementEnd)temp).Namespaces()[0].Uri());

        temp = _channel.ReadInbound();
        Assert.Null(temp);
    }

    /**
     * This test checks for different attributes in XML header
     */
    [Fact]
    public void ShouldDecodeXmlHeader()
    {
        object temp;

        Write(Xml3);

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlDocumentStart>(temp);
        Assert.Equal("1.1", ((XmlDocumentStart)temp).Version());
        Assert.Equal("UTF-8", ((XmlDocumentStart)temp).Encoding());
        Assert.True(((XmlDocumentStart)temp).Standalone());
        Assert.Equal("UTF-8", ((XmlDocumentStart)temp).EncodingScheme());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("netty", ((XmlElementStart)temp).Name());
        Assert.Equal("", ((XmlElementStart)temp).Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Namespace());
        Assert.Empty(((XmlElementStart)temp).Attributes());
        Assert.Empty(((XmlElementStart)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("netty", ((XmlElementEnd)temp).Name());
        Assert.Equal("", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("", ((XmlElementEnd)temp).Namespace());
        Assert.Empty(((XmlElementEnd)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.Null(temp);
    }

    /**
     * This test checks for no XML header
     */
    [Fact]
    public void ShouldDecodeWithoutHeader()
    {
        object temp;

        Write(Xml4);

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlDocumentStart>(temp);
        Assert.Null(((XmlDocumentStart)temp).Version());
        Assert.Equal("UTF-8", ((XmlDocumentStart)temp).Encoding());
        Assert.False(((XmlDocumentStart)temp).Standalone());
        Assert.Null(((XmlDocumentStart)temp).EncodingScheme());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementStart>(temp);
        Assert.Equal("netty", ((XmlElementStart)temp).Name());
        Assert.Equal("", ((XmlElementStart)temp).Prefix());
        Assert.Equal("", ((XmlElementStart)temp).Namespace());
        Assert.Empty(((XmlElementStart)temp).Attributes());
        Assert.Empty(((XmlElementStart)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.IsAssignableFrom<XmlElementEnd>(temp);
        Assert.Equal("netty", ((XmlElementEnd)temp).Name());
        Assert.Equal("", ((XmlElementEnd)temp).Prefix());
        Assert.Equal("", ((XmlElementEnd)temp).Namespace());
        Assert.Empty(((XmlElementEnd)temp).Namespaces());

        temp = _channel.ReadInbound();
        Assert.Null(temp);
    }

    private void Write(string content)
    {
        Assert.True(_channel.WriteInbound(Unpooled.CopiedBuffer(content, Encoding.UTF8)));
    }
}
