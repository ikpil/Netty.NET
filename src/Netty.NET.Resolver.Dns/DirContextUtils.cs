/*
 * Copyright 2018 The Netty Project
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
using System.Net;
using System.Net.NetworkInformation;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Resolver.Dns;

// The failure log names the BCL API instead of InitialDirContext.
internal static class DirContextUtils
{
    private static readonly IInternalLogger logger =
            InternalLoggerFactory.GetInstance(typeof(DirContextUtils));

    internal static void AddNameServers(List<EndPoint> defaultNameServers, int defaultPort)
    {
        try
        {
            foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                        networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (IPAddress server in networkInterface.GetIPProperties().DnsAddresses)
                {
                    EndPoint address = new IPEndPoint(server, defaultPort);
                    if (!defaultNameServers.Contains(address))
                    {
                        defaultNameServers.Add(address);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Debug("Unable to obtain nameservers via NetworkInterface", ex);
        }
    }
}
