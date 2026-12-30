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

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslDefaultApplicationProtocolNegotiator : IOpenSslApplicationProtocolNegotiator
{
    private readonly ApplicationProtocolConfig _config;

    internal OpenSslDefaultApplicationProtocolNegotiator(ApplicationProtocolConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public IList<string> Protocols()
    {
        return _config.SupportedProtocols();
    }

    public ApplicationProtocolConfig.Protocol Protocol()
    {
        return _config.NegotiationProtocol();
    }

    public ApplicationProtocolConfig.SelectorFailureBehavior SelectorFailureBehavior()
    {
        return _config.SelectorFailure();
    }

    public ApplicationProtocolConfig.SelectedListenerFailureBehavior SelectedListenerFailureBehavior()
    {
        return _config.ListenerFailure();
    }
}
