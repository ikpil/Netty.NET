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
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels;

namespace Netty.NET.Handler.Codec.Xml;

/// <summary>Decodes an incremental XML stream into document, element and content events.</summary>
public class XmlDecoder : ByteToMessageDecoder
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    // Parse declaration metadata separately because System.Xml rejects version 1.1.
    private static readonly Regex Declaration = new Regex(
        """\A<\?xml\s+version\s*=\s*(?:"(?<version>1\.[01])"|'(?<version>1\.[01])')""" +
        """(?:\s+encoding\s*=\s*(?:"(?<encoding>[\w.-]+)"|'(?<encoding>[\w.-]+)'))?""" +
        """(?:\s+standalone\s*=\s*(?:"(?<standalone>yes|no)"|'(?<standalone>yes|no)'))?\s*\?>\z""",
        RegexOptions.NonBacktracking);

    // Report the identifier or subset as text. Never load the DTD or install its declarations.
    private static readonly Regex DocType = new Regex(
        """\A<!DOCTYPE\s+(?<name>[^\s>\[]+)(?:\s+(?:SYSTEM|PUBLIC\s+(?:"[^"]*"|'[^']*'))""" +
        """\s+(?:"(?<system>[^"]*)"|'(?<system>[^']*)')(?:\s*\[(?<subset>[\s\S]*)\])?)?\s*>\z""",
        RegexOptions.NonBacktracking);

    private readonly XmlStreamFeeder _streamFeeder = new XmlStreamFeeder();
    private readonly XmlNamespaceManager _namespaces = new XmlNamespaceManager(new NameTable());
    private readonly Stack<XmlElementEnd> _elements = new Stack<XmlElementEnd>();
    private Encoding _encoding = Utf8;
    private bool _started;
    private bool _hasRoot;
    private bool _hasDtd;
    private bool _emptyElement;

    protected override void Decode(IChannelHandlerContext ctx, ByteBuf @in, IList<object> @out)
    {
        _streamFeeder.FeedInput(@in);

        while (_streamFeeder.HasInput())
        {
            if (!_started && !StartDocument(@out))
            {
                return;
            }

            if (_emptyElement)
            {
                EndElement(@out);
                _emptyElement = false;
            }

            if (_streamFeeder.Input.IsEmpty)
            {
                return;
            }

            int length = _streamFeeder.TokenLength(_encoding);
            if (length == 0)
            {
                return;
            }

            string token = _encoding.GetString(_streamFeeder.Input[..length]);
            _streamFeeder.Consume(length);
            ReadToken(token, @out);
        }
    }

    private bool StartDocument(IList<object> output)
    {
        ReadOnlySpan<byte> input = _streamFeeder.Input;
        if ("<?xml"u8.StartsWith(input))
        {
            return false;
        }

        string version = null;
        string scheme = null;
        bool standalone = false;

        if (input.StartsWith("<?xml"u8) && IsWhitespace((char)input[5]))
        {
            int length = _streamFeeder.TokenLength(_encoding);
            if (length == 0)
            {
                return false;
            }

            Match declaration = Declaration.Match(Utf8.GetString(input[..length]));
            if (!declaration.Success)
            {
                throw new XmlException("Invalid XML declaration.");
            }

            version = declaration.Groups["version"].Value;
            standalone = declaration.Groups["standalone"].Value == "yes";

            if (declaration.Groups["encoding"].Success)
            {
                _encoding = declaration.Groups["encoding"].Value.ToUpperInvariant() switch
                {
                    "UTF-8" or "UTF8" => Utf8,
                    "ISO-8859-1" or "ISO8859-1" => Encoding.Latin1,
                    "US-ASCII" or "ASCII" => Encoding.GetEncoding(20127,
                        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
                    _ => throw new XmlException("Unsupported XML encoding.")
                };
                scheme = _encoding.WebName.ToUpperInvariant();
            }

            _streamFeeder.Consume(length);
        }

        output.Add(new XmlDocumentStart(_encoding.WebName.ToUpperInvariant(), version, standalone, scheme));
        _started = true;
        return true;
    }

    private void ReadToken(string token, IList<object> output)
    {
        if (token.StartsWith("</", StringComparison.Ordinal))
        {
            string name = token[2..^1].TrimEnd(' ', '\t', '\r', '\n');

            if (!_elements.TryPeek(out XmlElementEnd end) ||
                name != (end.Prefix().Length == 0 ? end.Name() : end.Prefix() + ":" + end.Name()))
            {
                throw new XmlException("Unexpected closing element: " + name);
            }

            EndElement(output);
            return;
        }

        if (token.StartsWith("<!DOCTYPE", StringComparison.Ordinal))
        {
            Match dtd = DocType.Match(token);
            if (_hasDtd || _hasRoot || !dtd.Success)
            {
                throw new XmlException("Unexpected or malformed document type.");
            }

            XmlConvert.VerifyName(dtd.Groups["name"].Value);
            _hasDtd = true;
            string text = dtd.Groups["subset"].Success ? dtd.Groups["subset"].Value : dtd.Groups["system"].Value;
            output.Add(new XmlDTD(XmlConvert.VerifyXmlChars(text)));
            return;
        }

        if (_elements.Count == 0 && token[0] != '<')
        {
            foreach (char ch in token)
            {
                if (!IsWhitespace(ch))
                {
                    throw new XmlException("Unexpected content outside the root element.");
                }
            }

            return;
        }

        var context = new XmlParserContext(_namespaces.NameTable, _namespaces, null, System.Xml.XmlSpace.None);
        using var reader = new XmlTextReader(token, XmlNodeType.Element, context)
        {
            XmlResolver = null,
            DtdProcessing = DtdProcessing.Prohibit,
            EntityHandling = EntityHandling.ExpandCharEntities,
            Normalization = true
        };

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    StartElement(reader, output);
                    return;

                case XmlNodeType.ProcessingInstruction:
                    output.Add(new XmlProcessingInstruction(reader.Value, reader.Name));
                    break;

                case XmlNodeType.Text:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    output.Add(new XmlCharacters(XmlConvert.VerifyXmlChars(reader.Value)));
                    break;

                case XmlNodeType.Comment:
                    output.Add(new XmlComment(reader.Value));
                    break;

                case XmlNodeType.EntityReference:
                    output.Add(new XmlEntityReference(reader.LocalName, string.Empty));
                    break;

                case XmlNodeType.CDATA when _elements.Count != 0:
                    output.Add(new XmlCdata(reader.Value));
                    break;

                default:
                    throw new XmlException("Unexpected XML node: " + reader.NodeType);
            }
        }
    }

    private void StartElement(XmlTextReader reader, IList<object> output)
    {
        if (_elements.Count == 0 && _hasRoot)
        {
            throw new XmlException("Multiple root elements.");
        }

        _hasRoot = true;
        _emptyElement = reader.IsEmptyElement;
        var start = new XmlElementStart(reader.LocalName, reader.NamespaceURI, reader.Prefix);
        var end = new XmlElementEnd(reader.LocalName, reader.NamespaceURI, reader.Prefix);

        while (reader.MoveToNextAttribute())
        {
            if (reader.Prefix == "xmlns" || reader.Name == "xmlns")
            {
                string prefix = reader.Prefix.Length == 0 ? string.Empty : reader.LocalName;
                var ns = new XmlNamespace(prefix, reader.Value);
                start.Namespaces().Add(ns);
                end.Namespaces().Add(ns);
            }
            else
            {
                start.Attributes().Add(new XmlAttribute("CDATA", reader.LocalName, reader.Prefix,
                    reader.NamespaceURI, XmlConvert.VerifyXmlChars(reader.Value)));
            }

            while (reader.ReadAttributeValue())
            {
                if (reader.NodeType == XmlNodeType.EntityReference)
                {
                    throw new XmlException("Unexpanded entity in attribute value.");
                }
            }
        }

        _elements.Push(end);
        output.Add(start);
    }

    private void EndElement(IList<object> output)
    {
        // XmlTextReader pushed this namespace scope when it read the start tag.
        _namespaces.PopScope();
        output.Add(_elements.Pop());
    }

    private static bool IsWhitespace(char ch)
    {
        return ch is ' ' or '\t' or '\r' or '\n';
    }
}
