/*
 * Copyright 2022 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version
 * 2.0 (the "License"); you may not use this file except in compliance with the
 * License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations under
 * the License.
 */

using System;
using System.Collections;
using System.Collections.Generic;

namespace Netty.NET.Handler.Ssl;

/// <summary>
/// Certificate compression algorithms for TLS 1.3, in server preference order.
/// An empty configuration explicitly disables certificate compression.
/// </summary>
public sealed class OpenSslCertificateCompressionConfig : IEnumerable<OpenSslCertificateCompressionConfig.AlgorithmConfig>
{
    private readonly IReadOnlyList<AlgorithmConfig> _pairList;

    private OpenSslCertificateCompressionConfig(AlgorithmConfig[] pairs)
    {
        _pairList = Array.AsReadOnly(pairs);
    }

    public IEnumerator<AlgorithmConfig> GetEnumerator()
    {
        return _pairList.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public static Builder NewBuilder()
    {
        return new Builder();
    }

    public sealed class Builder
    {
        private readonly List<AlgorithmConfig> _algorithmList = new();

        internal Builder()
        {
        }

        /// <summary>
        /// Register the most preferred server algorithm first. The mode controls whether
        /// to advertise decompression, compress for supporting peers, or both.
        /// </summary>
        public Builder AddAlgorithm(IOpenSslCertificateCompressionAlgorithm algorithm, AlgorithmMode mode)
        {
            _algorithmList.Add(new AlgorithmConfig(algorithm, mode));
            return this;
        }

        public OpenSslCertificateCompressionConfig Build()
        {
            return new OpenSslCertificateCompressionConfig(_algorithmList.ToArray());
        }
    }

    public sealed class AlgorithmConfig
    {
        private readonly IOpenSslCertificateCompressionAlgorithm _algorithm;
        private readonly AlgorithmMode _mode;

        internal AlgorithmConfig(IOpenSslCertificateCompressionAlgorithm algorithm, AlgorithmMode mode)
        {
            ArgumentNullException.ThrowIfNull(algorithm);
            _algorithm = algorithm;
            _mode = mode;
        }

        public AlgorithmMode Mode()
        {
            return _mode;
        }

        public IOpenSslCertificateCompressionAlgorithm Algorithm()
        {
            return _algorithm;
        }
    }

    public enum AlgorithmMode
    {
        Compress,
        Decompress,
        Both
    }
}
