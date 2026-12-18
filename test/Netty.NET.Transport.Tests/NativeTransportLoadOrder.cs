/*
 * Copyright 2024 The Netty Project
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
using System.Reflection;
using System.Runtime.Loader;
using Netty.NET.Transport.Channels.Epoll;

namespace Netty.NET.Transport.Tests;

internal static class NativeTransportLoadOrder
{
    // Netty forks a fresh JVM for each order. Isolate both static initializers from the rest of this test run.
    internal static void Run(Action test)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "epoll and io_uring require Linux.");
        var context = new AssemblyLoadContext(test.Method.DeclaringType.Name, isCollectible: true);

        try
        {
            context.LoadFromAssemblyPath(typeof(Epoll).Assembly.Location);
            Assembly tests = context.LoadFromAssemblyPath(test.Method.Module.Assembly.Location);
            Type type = tests.GetType(test.Method.DeclaringType.FullName, throwOnError: true);
            MethodInfo method = type.GetMethod(test.Method.Name, BindingFlags.NonPublic | BindingFlags.Static);
            method.CreateDelegate<Action>()();
        }
        finally
        {
            context.Unload();
        }
    }
}
