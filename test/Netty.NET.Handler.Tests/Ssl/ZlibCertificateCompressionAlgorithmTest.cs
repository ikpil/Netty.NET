/*
 * Copyright 2026 The Netty Project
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
using System.IO;
using System.Text;
using Netty.NET.Handler.Ssl;

namespace Netty.NET.Handler.Tests.Ssl;

public class ZlibCertificateCompressionAlgorithmTest
{
    private readonly ZlibCertificateCompressionAlgorithm _algorithm = ZlibCertificateCompressionAlgorithm.INSTANCE;

    [Fact]
    public void RoundTrip()
    {
        byte[] certificate = new byte[16384];
        byte[] value = Encoding.ASCII.GetBytes("certificate-chain");
        for (int i = 0; i < certificate.Length; i += value.Length)
        {
            Array.Copy(value, 0, certificate, i, Math.Min(value.Length, certificate.Length - i));
        }

        byte[] compressed = _algorithm.Compress(null, certificate);

        Assert.Equal(certificate, _algorithm.Decompress(null, certificate.Length, compressed));
        Assert.Equal(1, _algorithm.AlgorithmId());
    }

    [Fact]
    public void RejectsOutputLargerThanAdvertised()
    {
        byte[] certificate = Encoding.ASCII.GetBytes("certificate-chain");
        byte[] compressed = _algorithm.Compress(null, certificate);

        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, certificate.Length - 1, compressed));
    }

    [Fact]
    public void RejectsOutputSmallerThanAdvertised()
    {
        byte[] certificate = Encoding.ASCII.GetBytes("certificate-chain");
        byte[] compressed = _algorithm.Compress(null, certificate);

        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, certificate.Length + 1, compressed));
    }

    [Fact]
    public void RejectsTrailingInput()
    {
        byte[] certificate = Encoding.ASCII.GetBytes("certificate-chain");
        byte[] compressed = _algorithm.Compress(null, certificate);
        Array.Resize(ref compressed, compressed.Length + 1);

        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, certificate.Length, compressed));
    }

    [Fact]
    public void RejectsMalformedInput()
    {
        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, 16, [1, 2, 3, 4]));
    }

    [Fact]
    public void RejectsPresetDictionary()
    {
        byte[] certificate = Encoding.ASCII.GetBytes("certificate-chain");
        // Java Deflater.setDictionary("dictionary") with the same ASCII input as the upstream test.
        byte[] compressed = Convert.FromHexString("78bb16c004374b4e2d2ac94ccb4c4e2c49d54dce48cccc03003d4406b4");

        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, certificate.Length, compressed));
    }

    [Fact]
    public void JavaDeflaterInputRequiresCompleteTrailer()
    {
        byte[] certificate = Encoding.ASCII.GetBytes("certificate-chain");
        byte[] compressed = Convert.FromHexString("789c4b4e2d2ac94ccb4c4e2c49d54dce48cccc03003d4406b4");

        Assert.Equal(certificate, _algorithm.Decompress(null, certificate.Length, compressed));
        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, certificate.Length, compressed[..^1]));
    }

    [Fact]
    public void RejectsLengthLargerThanTlsMaximum()
    {
        Assert.Throws<InvalidDataException>(() => _algorithm.Decompress(null, 0x1000000, []));
    }
}
