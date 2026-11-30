/*
 * Copyright 2017 The Netty Project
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

using System.IO;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common.Internal;
using Assert = XunitAssertMessages.AssertM;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Tests.Ssl;

/**
 * Wraps the given {@link SSLEngine} to add extra tests while executing methods if possible / needed.
 */
public static class Java8SslTestUtils
{

    public static X509Certificate2[] LoadCertCollection(params string[] resourceNames)
    {

        X509Certificate2[] certCollection = new X509Certificate2[resourceNames.Length];

        for (int i = 0; i < resourceNames.Length; i++)
        {
            string resourceName = resourceNames[i];

            using (IOStream @is = GetResourceAsStream(resourceName))
            {
                Assert.NotNull(@is, "Cannot find " + resourceName);
                MemoryStream bytes = new MemoryStream();
                @is.CopyTo(bytes);
                certCollection[i] = X509CertificateLoader.LoadCertificate(bytes.ToArray());
            }
        }

        return certCollection;
    }

    private static IOStream GetResourceAsStream(string resourceName)
    {
        FileInfo file = ResourcesUtil.GetFile(typeof(SslContextTest), resourceName);
        return file.Exists ? file.OpenRead() : null;
    }
}
