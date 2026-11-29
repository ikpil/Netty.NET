/*
 * Copyright 2012 The Netty Project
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
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Netty.NET.Transport.Tests;

internal static class TestUtils
{
    /**
     * Return {@code true} if SCTP is supported by the running os.
     *
     */
    public static bool IsSctpSupported()
    {
        string os = (OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription).ToLowerInvariant();
        if ("unix".Equals(os) || "linux".Equals(os) || "sun".Equals(os) || "solaris".Equals(os))
        {
            try
            {
                // Try to open a SCTP Channel, by using reflection to make it compile also on
                // operation systems that not support SCTP like OSX and Windows
                Socket channel = (Socket) typeof(Socket)
                    .GetConstructor(new[] { typeof(SocketType), typeof(ProtocolType) })!
                    .Invoke(new object[] { SocketType.Stream, (ProtocolType) 132 });

                try
                {
                    channel.Close();
                }
                catch (SocketException)
                {
                    // ignore
                }
            }
            catch (NotSupportedException e)
            {
                // This exception may get thrown if the OS does not have
                // the shared libs installed.
                Console.Write("Not supported: " + e.Message);
                return false;
            }
            catch (Exception t)
            {
                if (!(t is SocketException))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    /**
     * Returns the method name of the current test.
     */
    public static string TestMethodName(ITestContext testInfo)
    {
        string testMethodName = testInfo.TestMethod?.MethodName ?? "[unknown method]";
        if (testMethodName.Contains('['))
        {
            testMethodName = testMethodName.Substring(0, testMethodName.IndexOf('['));
        }

        return testMethodName;
    }
}
