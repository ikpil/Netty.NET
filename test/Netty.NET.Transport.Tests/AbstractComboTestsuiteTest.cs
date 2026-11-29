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

using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Transport.Tests;

[Collection("io.netty.testsuite.transport")]
public abstract class AbstractComboTestsuiteTest<SB, CB> where SB : class where CB : class
{
    protected readonly IInternalLogger logger;
    protected volatile CB cb;
    protected volatile SB sb;

    protected AbstractComboTestsuiteTest()
    {
        logger = InternalLoggerFactory.GetInstance(GetType());
    }

    protected abstract List<TestsuitePermutation.IBootstrapComboFactory<SB, CB>> NewFactories();

    protected virtual List<IByteBufAllocator> NewAllocators()
    {
        return TestsuitePermutation.Allocator();
    }

    protected async Task Run(ITestContext testInfo, Runner runner)
    {
        List<TestsuitePermutation.IBootstrapComboFactory<SB, CB>> combos = NewFactories();
        string methodName = TestUtils.TestMethodName(testInfo);

        foreach (IByteBufAllocator allocator in NewAllocators())
        {
            int i = 0;

            foreach (TestsuitePermutation.IBootstrapComboFactory<SB, CB> e in combos)
            {
                sb = e.NewServerInstance();
                cb = e.NewClientInstance();
                Configure(sb, cb, allocator);
                logger.Info(string.Format(CultureInfo.CurrentCulture,
                        "Running: {0} {1} of {2} ({3} + {4}) with {5}",
                        methodName, ++ i, combos.Count, sb, cb, StringUtil.SimpleClassName(allocator)));
                await runner(sb, cb);
            }
        }
    }

    protected abstract void Configure(SB sb, CB cb, IByteBufAllocator allocator);

    public delegate Task Runner(SB sb, CB cb);
}
