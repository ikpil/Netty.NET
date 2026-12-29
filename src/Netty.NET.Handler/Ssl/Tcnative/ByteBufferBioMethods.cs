/*
 * Copyright 2016 The Netty Project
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
/*
 *  Licensed to the Apache Software Foundation (ASF) under one or more
 *  contributor license agreements.  See the NOTICE file distributed with
 *  this work for additional information regarding copyright ownership.
 *  The ASF licenses this file to You under the Apache License, Version 2.0
 *  (the "License"); you may not use this file except in compliance with
 *  the License.  You may obtain a copy of the License at
 *
 *      http://www.apache.org/licenses/LICENSE-2.0
 *
 *  Unless required by applicable law or agreed to in writing, software
 *  distributed under the License is distributed on an "AS IS" BASIS,
 *  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 *  See the License for the specific language governing permissions and
 *  limitations under the License.
 */

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Netty.NET.Handler.Ssl.Tcnative;

internal static class ByteBufferBioMethods
{
    private const int BIO_TYPE_MEM = 0x0401;
    private const int BIO_FLAGS_READ = 1;
    private const int BIO_FLAGS_WRITE = 2;
    private const int BIO_FLAGS_IO_SPECIAL = 4;
    private const int BIO_FLAGS_SHOULD_RETRY = 8;
    private const int BIO_FLAGS_RETRY = BIO_FLAGS_READ | BIO_FLAGS_WRITE | BIO_FLAGS_IO_SPECIAL | BIO_FLAGS_SHOULD_RETRY;
    private const int BIO_CTRL_GET_CLOSE = 8;
    private const int BIO_CTRL_SET_CLOSE = 9;
    private const int BIO_CTRL_FLUSH = 11;
    private const int BIO_C_SET_FD = 104;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NewMethod(int type, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetMethod(IntPtr method, IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMethod(IntPtr method);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetPointer(IntPtr bio, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetPointer(IntPtr bio);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetValue(IntPtr bio, int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int BioOperation(IntPtr bio);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Transfer(IntPtr bio, ref byte data, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PutString(IntPtr bio, ref byte text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate CLong Control(IntPtr bio, int command, CLong number, IntPtr pointer);

    private static readonly SetPointer BIO_set_data = LibCrypto.Bind<SetPointer>(nameof(BIO_set_data));
    private static readonly GetPointer BIO_get_data = LibCrypto.Bind<GetPointer>(nameof(BIO_get_data));
    private static readonly SetValue BIO_set_shutdown = LibCrypto.Bind<SetValue>(nameof(BIO_set_shutdown));
    private static readonly BioOperation BIO_get_shutdown = LibCrypto.Bind<BioOperation>(nameof(BIO_get_shutdown));
    private static readonly SetValue BIO_set_init = LibCrypto.Bind<SetValue>(nameof(BIO_set_init));
    private static readonly SetValue BIO_clear_flags = LibCrypto.Bind<SetValue>(nameof(BIO_clear_flags));
    private static readonly SetValue BIO_set_flags = LibCrypto.Bind<SetValue>(nameof(BIO_set_flags));

    // OpenSSL stores function pointers. Keep the delegates rooted for the shared method's lifetime.
    private static readonly Transfer WriteCallback = Write;
    private static readonly Transfer ReadCallback = Read;
    private static readonly PutString PutsCallback = Puts;
    private static readonly Transfer GetsCallback = Gets;
    private static readonly Control CtrlCallback = Ctrl;
    private static readonly BioOperation CreateCallback = Create;
    private static readonly BioOperation DestroyCallback = Destroy;

    private static readonly FreeMethod BIO_meth_free = LibCrypto.Bind<FreeMethod>(nameof(BIO_meth_free));
    private static readonly MethodHandle Method = InitBioMethods();

    private sealed class MethodHandle : SafeHandle
    {
        internal MethodHandle(IntPtr method) : base(IntPtr.Zero, true)
        {
            SetHandle(method);
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            BIO_meth_free(handle);
            return true;
        }
    }

    internal static IntPtr NewBio()
    {
        return LibCrypto.Functions.BIO_new(Method.DangerousGetHandle());
    }

    private static MethodHandle InitBioMethods()
    {
        var create = LibCrypto.Bind<NewMethod>("BIO_meth_new");
        IntPtr method = create(BIO_TYPE_MEM, "Java ByteBuffer");
        if (method == IntPtr.Zero)
        {
            throw new InvalidOperationException(SSL.GetLastError());
        }

        try
        {
            Register(method, "BIO_meth_set_write", WriteCallback);
            Register(method, "BIO_meth_set_read", ReadCallback);
            Register(method, "BIO_meth_set_puts", PutsCallback);
            Register(method, "BIO_meth_set_gets", GetsCallback);
            Register(method, "BIO_meth_set_ctrl", CtrlCallback);
            Register(method, "BIO_meth_set_create", CreateCallback);
            Register(method, "BIO_meth_set_destroy", DestroyCallback);
            return new MethodHandle(method);
        }
        catch
        {
            BIO_meth_free(method);
            throw;
        }
    }

    private static void Register(IntPtr method, string symbol, Delegate callback)
    {
        var set = LibCrypto.Bind<SetMethod>(symbol);
        if (set(method, Marshal.GetFunctionPointerForDelegate(callback)) != 1)
        {
            throw new InvalidOperationException(symbol + " failed");
        }
    }

    internal static ByteBufferBio GetData(IntPtr bio)
    {
        IntPtr data = BIO_get_data(bio);
        return data == IntPtr.Zero ? null : (ByteBufferBio)GCHandle.FromIntPtr(data).Target;
    }

    private static int Create(IntPtr bio)
    {
        GCHandle data;
        try
        {
            data = GCHandle.Alloc(new ByteBufferBio());
        }
        catch (OutOfMemoryException)
        {
            return 0;
        }

        BIO_set_data(bio, GCHandle.ToIntPtr(data));
        BIO_set_shutdown(bio, 1);
        BIO_set_init(bio, 1);
        return 1;
    }

    private static int Destroy(IntPtr bio)
    {
        if (bio == IntPtr.Zero)
        {
            return 0;
        }

        IntPtr pointer = BIO_get_data(bio);
        if (pointer != IntPtr.Zero)
        {
            GCHandle data = GCHandle.FromIntPtr(pointer);
            ((ByteBufferBio)data.Target).Destroy();
            data.Free();
            BIO_set_data(bio, IntPtr.Zero);
        }

        return 1;
    }

    private static int Write(IntPtr bio, ref byte input, int length)
    {
        BIO_clear_flags(bio, BIO_FLAGS_RETRY);
        if (Unsafe.IsNullRef(ref input) || length <= 0)
        {
            return 0;
        }

        try
        {
            int written = GetData(bio).WriteToByteBuffer(MemoryMarshal.CreateReadOnlySpan(ref input, length));
            if (written < 0)
            {
                BIO_set_flags(bio, BIO_FLAGS_WRITE | BIO_FLAGS_SHOULD_RETRY);
            }

            return written;
        }
        catch (Exception)
        {
            // Managed memory access failures cannot unwind through OpenSSL. Fail without a retry flag.
            return -1;
        }
    }

    private static int Read(IntPtr bio, ref byte output, int length)
    {
        BIO_clear_flags(bio, BIO_FLAGS_RETRY);
        if (Unsafe.IsNullRef(ref output) || length <= 0)
        {
            return 0;
        }

        try
        {
            int read = GetData(bio).ReadFromByteBuffer(MemoryMarshal.CreateSpan(ref output, length));
            if (read < 0)
            {
                BIO_set_flags(bio, BIO_FLAGS_READ | BIO_FLAGS_SHOULD_RETRY);
            }

            return read;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static int Puts(IntPtr bio, ref byte text)
    {
        // BIO_puts supplies a NUL-terminated byte string.
        int length = 0;
        while (!Unsafe.IsNullRef(ref text) && Unsafe.Add(ref text, length) != 0)
        {
            length++;
        }

        return Write(bio, ref text, length);
    }

    private static int Gets(IntPtr bio, ref byte output, int length)
    {
        return -2;
    }

    private static CLong Ctrl(IntPtr bio, int command, CLong number, IntPtr pointer)
    {
        switch (command)
        {
            case BIO_CTRL_GET_CLOSE:
                return new CLong(BIO_get_shutdown(bio));
            case BIO_CTRL_SET_CLOSE:
                BIO_set_shutdown(bio, (int)number.Value);
                return new CLong(1);
            case BIO_CTRL_FLUSH:
            case BIO_C_SET_FD:
                return new CLong(1);
            default:
                return default;
        }
    }
}
