/*
 * Copyright 2019 The Netty Project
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
using System.Threading;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal abstract class SSLTask
{
    private readonly WeakReference<SSL.Connection> ssl;
    private int didRun;
    private bool complete;

    internal int ReturnValue { get; private set; }
    internal bool Complete => Volatile.Read(ref complete);

    protected SSLTask(SSL.Connection ssl)
    {
        this.ssl = new WeakReference<SSL.Connection>(ssl);
    }

    internal void Run()
    {
        Run(static () => { });
    }

    protected void Run(Action completeCallback)
    {
        if (Interlocked.Exchange(ref didRun, 1) == 0)
        {
            if (ssl.TryGetTarget(out SSL.Connection connection) && !connection.IsClosed)
            {
                RunTask(connection, result =>
                {
                    ReturnValue = result;
                    Volatile.Write(ref complete, true);
                    completeCallback();
                });
                return;
            }

            Volatile.Write(ref complete, true);
        }

        completeCallback();
    }

    protected abstract void RunTask(SSL.Connection ssl, Action<int> taskCallback);
}
