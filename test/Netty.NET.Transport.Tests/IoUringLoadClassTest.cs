/*
 * Copyright 2025 The Netty Project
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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringLoadClassTest
{
    [Theory]
    [InlineData(typeof(IoUringSocketChannel))]
    [InlineData(typeof(IoUringServerSocketChannel))]
    [InlineData(typeof(IoUringDatagramChannel))]
    [InlineData(typeof(IoUringDomainSocketChannel))]
    [InlineData(typeof(IoUringServerDomainSocketChannel))]
    [InlineData(typeof(IoUringIoHandler))]
    public void TestLoadClassesWorkWithoutNativeLib(Type type)
    {
        WithoutNativeLibrary(assembly =>
        {
            Type isolated = assembly.GetType(type.FullName, throwOnError: true);
            RuntimeHelpers.RunClassConstructor(isolated.TypeHandle);
        });
    }

    [Fact]
    public void TestCheckAvailability()
    {
        WithoutNativeLibrary(assembly =>
        {
            Type type = assembly.GetType(typeof(IoUring).FullName, throwOnError: true);
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var ensure = type.GetMethod(nameof(IoUring.EnsureAvailability), flags).CreateDelegate<Action>();
            var available = type.GetMethod(nameof(IoUring.IsAvailable), flags).CreateDelegate<Func<bool>>();
            var cause = type.GetMethod(nameof(IoUring.UnavailabilityCause), flags).CreateDelegate<Func<Exception>>();

            var error = Assert.Throws<PlatformNotSupportedException>(ensure);
            Assert.False(available());
            Assert.NotNull(cause());
            Assert.Same(cause(), error.InnerException);
        });
    }

    private static void WithoutNativeLibrary(Action<Assembly> test)
    {
        // Only this copy of the transport assembly should fail native resolution.
        var context = new AssemblyLoadContext(nameof(IoUringLoadClassTest), isCollectible: true);
        try
        {
            Assembly transport = context.LoadFromAssemblyPath(typeof(IoUring).Assembly.Location);
            NativeLibrary.SetDllImportResolver(transport, static (name, _, _) => throw new DllNotFoundException(name));
            test(transport);
        }
        finally
        {
            context.Unload();
        }
    }
}
