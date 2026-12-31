/*
 * Copyright 2020 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using System;
using System.Runtime.InteropServices;
using static Netty.NET.Handler.Ssl.Tcnative.LibSsl.Functions;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class SSLSession
{
    internal static byte[] GetSessionId(IntPtr session)
    {
        IntPtr data = SSL_SESSION_get_id(session, out uint length);
        byte[] id = new byte[length];
        Marshal.Copy(data, id, 0, id.Length);
        return id;
    }

    internal static bool UpRef(IntPtr session)
    {
        return SSL_SESSION_up_ref(session) == 1;
    }

    internal static void Free(IntPtr session)
    {
        SSL_SESSION_free(session);
    }

    internal static bool ShouldBeSingleUse(IntPtr session)
    {
        return LibCrypto.BoringSsl && session != IntPtr.Zero && SSL_SESSION_should_be_single_use(session) != 0;
    }
}
