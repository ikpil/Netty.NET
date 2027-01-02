/*
 * Copyright 2021 The Netty Project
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

using System.Collections.Generic;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Tests.Ssl.SSLEngineTest;

namespace Netty.NET.Handler.Tests.Ssl;

internal sealed class OpenSslEngineTestParam : SSLEngineTestParam
{
    private readonly bool _useTasks;
    private readonly bool _useTickets;

    internal static void ExpandCombinations(SSLEngineTestParam param, ICollection<OpenSslEngineTestParam> output)
    {
        output.Add(new OpenSslEngineTestParam(true, false, param));
        output.Add(new OpenSslEngineTestParam(false, false, param));
        if (OpenSsl.IsBoringSSL())
        {
            output.Add(new OpenSslEngineTestParam(true, true, param));
            output.Add(new OpenSslEngineTestParam(false, true, param));
        }
    }

    internal static ReferenceCountedOpenSslContext WrapContext(SSLEngineTestParam param, SslContext context)
    {
        var ctx = (ReferenceCountedOpenSslContext)context;
        // Java's OpenSslContext covers the finalizer-backed provider only.
        if (ctx is OpenSslClientContext or OpenSslServerContext)
        {
            if (param is OpenSslEngineTestParam openSslParam)
            {
                SSLContext.SetUseTasks(ctx.Ctx, openSslParam._useTasks);
                if (openSslParam._useTickets)
                {
                    ctx.SessionContext().SetTicketKeys();
                }
            }

            // Explicitly enable the session cache as it is disabled by default on the client.
            ctx.SessionContext().SetSessionCacheEnabled(true);
        }

        return ctx;
    }

    internal bool UseTasks => _useTasks;

    internal static bool IsUsingTickets(SSLEngineTestParam param)
    {
        return param is OpenSslEngineTestParam { _useTickets: true };
    }

    private OpenSslEngineTestParam(bool useTasks, bool useTickets, SSLEngineTestParam param)
        : base(param.Type(), param.Combo(), param.Delegate())
    {
        _useTasks = useTasks;
        _useTickets = useTickets;
    }

    public override string ToString()
    {
        return $"OpenSslEngineTestParam{{type={Type()}, protocolCipherCombo={Combo()}, delegate={Delegate()}, " +
            $"useTasks={_useTasks}, useTickets={_useTickets}}}";
    }
}
