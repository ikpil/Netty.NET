/*
 * Copyright 2015 The Netty Project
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

/*
 * Copyright 2014 Twitter, Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.IO;
using Netty.NET.Common.Internal;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Codec.Http2.Tests;

public class HpackTest
{

    private const string TEST_DIR = "/io/netty/handler/codec/http2/testdata/";

    public static TheoryData<FileInfo> Files()
    {
        FileInfo[] files = new DirectoryInfo(ResourcesUtil.GetFile(typeof(HpackTest), TEST_DIR.Substring(1)).FullName)
                .GetFiles();
        ObjectUtil.CheckNotNull(files, "files");

        TheoryData<FileInfo> data = new TheoryData<FileInfo>();

        foreach (FileInfo file in files)
        {
            data.Add(file);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Files), DisableDiscoveryEnumeration = true)]
    public void Test(FileInfo file)
    {
        using (IOStream @is = File.OpenRead(
                   ResourcesUtil.GetFile(typeof(HpackTest), TEST_DIR.Substring(1) + file.Name).FullName))
        {
            HpackTestCase hpackTestCase = HpackTestCase.Load(@is);
            hpackTestCase.TestCompress();
            hpackTestCase.TestDecompress();
        }
    }
}
