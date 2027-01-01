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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static Netty.NET.Handler.Ssl.Tcnative.SSL;
using static Netty.NET.Handler.Ssl.Tcnative.LibSsl.Functions;

namespace Netty.NET.Handler.Ssl.Tcnative;

// SSL_PRIVATE_KEY_METHOD is borrowed by SSL_CTX and all connections made from it.
internal static class SSLPrivateKeyMethod
{
    internal const int Success = 0;
    internal const int Retry = 1;
    internal const int Failure = 2;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SignCallback(IntPtr ssl, IntPtr output, out nuint length, nuint capacity,
        ushort algorithm, IntPtr input, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int DecryptCallback(IntPtr ssl, IntPtr output, out nuint length, nuint capacity,
        IntPtr input, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int CompleteCallback(IntPtr ssl, IntPtr output, out nuint length, nuint capacity);

    private static readonly SignCallback Sign = SignJava;
    private static readonly DecryptCallback Decrypt = DecryptJava;
    private static readonly CompleteCallback Complete = CompleteJava;
    private static readonly IntPtr[] Methods = GC.AllocateArray<IntPtr>(3, pinned: true);
    internal static readonly IntPtr Address;

    static SSLPrivateKeyMethod()
    {
        Methods[0] = Marshal.GetFunctionPointerForDelegate(Sign);
        Methods[1] = Marshal.GetFunctionPointerForDelegate(Decrypt);
        Methods[2] = Marshal.GetFunctionPointerForDelegate(Complete);
        Address = Marshal.UnsafeAddrOfPinnedArrayElement(Methods, 0);
    }

    private static SslState GetState(IntPtr ssl)
    {
        IntPtr data = SSL_get_ex_data(ssl, SSLContext.AppData.SslIndex);
        return data == IntPtr.Zero ? null : (SslState)GCHandle.FromIntPtr(data).Target;
    }

    private static int SignJava(IntPtr ssl, IntPtr output, out nuint length, nuint capacity,
        ushort algorithm, IntPtr input, nuint size)
    {
        return Invoke(ssl, output, out length, capacity, algorithm, input, size);
    }

    private static int DecryptJava(IntPtr ssl, IntPtr output, out nuint length, nuint capacity,
        IntPtr input, nuint size)
    {
        return Invoke(ssl, output, out length, capacity, null, input, size);
    }

    private static int Invoke(IntPtr ssl, IntPtr output, out nuint length, nuint capacity,
        ushort? algorithm, IntPtr input, nuint size)
    {
        length = 0;
        Connection connection = null;
        try
        {
            var state = GetState(ssl);
            if (state == null || state.Task != null)
            {
                return Failure;
            }

            var method = Volatile.Read(ref state.Context.PrivateKeyMethod);
            connection = state.Context.Engines.Get(ssl);
            if (method == null || connection == null)
            {
                return Failure;
            }

            byte[] bytes = new byte[checked((int)size)];
            Marshal.Copy(input, bytes, 0, bytes.Length);

            Task<byte[]> operation = null;
            if (!Volatile.Read(ref state.Context.UseTasks))
            {
                operation = algorithm.HasValue ? method.Sign(ssl, algorithm.Value, bytes) : method.Decrypt(ssl, bytes);
                if (operation.IsCompleted)
                {
                    return CopyResult(operation.GetAwaiter().GetResult(), output, out length, capacity);
                }
            }

            // Never keep native input or output pointers while an external operation is pending.
            state.TaskConsumed = false;
            state.Task = new PrivateKeyTask(connection, method, algorithm, bytes, operation);
            return Retry;
        }
        catch (Exception cause)
        {
            // A managed exception must never cross the native callback boundary.
            if (connection != null && connection.PendingException == null)
            {
                connection.InitHandshakeException(cause);
            }

            return Failure;
        }
    }

    private static int CompleteJava(IntPtr ssl, IntPtr output, out nuint length, nuint capacity)
    {
        length = 0;
        try
        {
            var state = GetState(ssl);
            if (state == null)
            {
                return Failure;
            }

            if (state.Task == null && !Volatile.Read(ref state.Context.UseTasks))
            {
                return Success;
            }

            if (state.Task is not PrivateKeyTask task)
            {
                return Failure;
            }

            if (!task.Complete)
            {
                return Retry;
            }

            state.Task = null;
            return task.ReturnValue == 1 ? CopyResult(task.Result, output, out length, capacity) : Failure;
        }
        catch (Exception)
        {
            return Failure;
        }
    }

    private static int CopyResult(byte[] result, IntPtr output, out nuint length, nuint capacity)
    {
        length = 0;
        if (result == null || (nuint)result.Length > capacity)
        {
            return Failure;
        }

        Marshal.Copy(result, 0, output, result.Length);
        length = (nuint)result.Length;
        return Success;
    }

    private sealed class PrivateKeyTask(Connection connection, IAsyncSSLPrivateKeyMethod method,
        ushort? algorithm, byte[] input, Task<byte[]> pending) : SSLTask(connection)
    {
        internal byte[] Result { get; private set; }

        protected override void RunTask(Connection ssl, Action<int> taskCallback)
        {
            Task<byte[]> operation;
            try
            {
                IntPtr pointer = ssl.DangerousGetHandle();
                operation = pending ?? (algorithm.HasValue
                    ? method.Sign(pointer, algorithm.Value, input)
                    : method.Decrypt(pointer, input));
            }
            catch (Exception)
            {
                taskCallback(0);
                return;
            }

            void OnResult()
            {
                if (operation.IsCompletedSuccessfully)
                {
                    Result = operation.Result;
                    taskCallback(1);
                }
                else
                {
                    _ = operation.Exception;
                    taskCallback(0);
                }
            }

            if (operation.IsCompleted)
            {
                OnResult();
            }
            else
            {
                operation.ConfigureAwait(false).GetAwaiter().OnCompleted(OnResult);
            }
        }
    }
}
