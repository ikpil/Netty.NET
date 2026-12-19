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
using System.Buffers;
using System.Text;
using System.Xml;
using Netty.NET.Buffer;

namespace Netty.NET.Handler.Codec.Xml;

// XmlReader treats end of input as final. Keep unfinished tokens between channel reads.
internal sealed class XmlStreamFeeder
{
    private readonly ArrayBufferWriter<byte> _pending = new();
    private int _offset;
    private int _scan;
    private byte _quote;
    private bool _inSubset;
    private bool _inComment;
    private int _entity = -1;
    private bool _first = true;

    internal void FeedInput(ByteBuf input)
    {
        if (_offset != 0)
        {
            ReadOnlySpan<byte> remaining = Input;
            _pending.ResetWrittenCount();
            _pending.Write(remaining);
            _offset = 0;
        }

        int length = input.ReadableBytes();
        input.ReadBytes(_pending.GetSpan(length)[..length]);
        _pending.Advance(length);
    }

    internal ReadOnlySpan<byte> Input => _pending.WrittenSpan[_offset..];

    internal void Consume(int length)
    {
        _offset += length;
        _scan = 0;
        _entity = -1;
    }

    internal bool HasInput()
    {
        if (_first)
        {
            if (Input.Length < 3 && "\uFEFF"u8.StartsWith(Input))
            {
                return false;
            }

            if (Input.StartsWith("\uFEFF"u8))
            {
                Consume(3);
            }

            _first = false;
        }

        return !Input.IsEmpty;
    }

    internal int TokenLength(Encoding encoding)
    {
        ReadOnlySpan<byte> data = Input;
        if (data[0] != '<')
        {
            return TextLength(data, encoding);
        }

        bool instruction = data.StartsWith("<?"u8);
        bool comment = data.StartsWith("<!--"u8);
        bool cdata = data.StartsWith("<![CDATA["u8);
        bool doctype = data.StartsWith("<!DOCTYPE"u8);

        for (; _scan < data.Length; _scan++)
        {
            byte b = data[_scan];

            if (instruction || comment || cdata)
            {
                if (b == '>' && data[..(_scan + 1)].EndsWith(instruction ? "?>"u8 : comment ? "-->"u8 : "]]>"u8))
                {
                    return _scan + 1;
                }

                continue;
            }

            if (_quote != 0)
            {
                if (b == _quote)
                {
                    _quote = 0;
                }

                continue;
            }

            if (_inComment)
            {
                if (b == '>' && data[..(_scan + 1)].EndsWith("-->"u8))
                {
                    _inComment = false;
                }

                continue;
            }

            if (b == '"' || b == '\'')
            {
                _quote = b;
            }
            else if (doctype && b == '[')
            {
                _inSubset = true;
            }
            else if (_inSubset && b == ']')
            {
                _inSubset = false;
            }
            else if (_inSubset && b == '-' && data[..(_scan + 1)].EndsWith("<!--"u8))
            {
                _inComment = true;
            }
            else if (!_inSubset && b == '>')
            {
                return _scan + 1;
            }
        }

        return 0;
    }

    private int TextLength(ReadOnlySpan<byte> data, Encoding encoding)
    {
        for (; _scan < data.Length; _scan++)
        {
            byte b = data[_scan];
            if (b == '<')
            {
                return _scan;
            }

            if (b == '&')
            {
                if (_entity >= 0)
                {
                    throw new XmlException("Unterminated entity reference.");
                }

                _entity = _scan;
            }
            else if (b == ';')
            {
                _entity = -1;
            }
        }

        if (_entity >= 0)
        {
            return _entity;
        }

        if (data[^1] == '\r')
        {
            return data.Length - 1;
        }

        if (encoding.CodePage == Encoding.UTF8.CodePage && data[^1] >= 0x80)
        {
            int start = data.Length - 1;
            while (start > 0 && (data[start] & 0xC0) == 0x80)
            {
                start--;
            }

            if (Rune.DecodeFromUtf8(data[start..], out _, out _) == OperationStatus.NeedMoreData)
            {
                return start;
            }
        }

        return data.Length;
    }
}
