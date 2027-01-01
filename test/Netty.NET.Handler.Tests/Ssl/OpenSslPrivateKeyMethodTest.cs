/*
 * Copyright 2019 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License, version
 * 2.0 (the "License"); you may not use this file except in compliance with the
 * License. You may obtain a copy of the License at:
 *
 * https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations under
 * the License.
 */

using System;
using System.Runtime.InteropServices;
using AuthenticationException = System.Security.Authentication.AuthenticationException;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Common.Concurrent;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Util;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Local;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;
using static Netty.NET.Handler.Ssl.IOpenSslPrivateKeyMethod;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslPrivateKeyMethodTest(OpenSslPrivateKeyMethodTest.BeforeAllAndAfterAll fixture)
    : IClassFixture<OpenSslPrivateKeyMethodTest.BeforeAllAndAfterAll>
{
    public sealed class BeforeAllAndAfterAll : IAsyncDisposable
    {
        private readonly Lazy<MultiThreadIoEventLoopGroup> group =
            new Lazy<MultiThreadIoEventLoopGroup>(() => new MultiThreadIoEventLoopGroup(LocalIoHandler.NewFactory()));

        internal MultiThreadIoEventLoopGroup Group => group.Value;

        public async ValueTask DisposeAsync()
        {
            if (group.IsValueCreated)
            {
                await Group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
            }
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public Task TestPrivateKeyMethod(bool delegated, bool asyncMethod, bool newThread)
    {
        return Handshake(false, false, delegated, asyncMethod, newThread);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TestPrivateKeyMethodFailsBecauseOfException(bool delegated)
    {
        return Handshake(true, false, delegated, false, false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TestPrivateKeyMethodFailsBecauseOfNull(bool delegated)
    {
        return Handshake(true, true, delegated, false, false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AsyncPrivateKeyMethodFails(bool returnNull)
    {
        return Handshake(true, returnNull, false, true, true);
    }

    [Fact]
    public async Task AsyncPrivateKeyMethodOnSharedEventLoop()
    {
        var group = new MultiThreadIoEventLoopGroup(1, LocalIoHandler.NewFactory());
        try
        {
            await Handshake(false, false, false, true, true, group);
        }
        finally
        {
            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }
    }

    private async Task Handshake(bool fail, bool returnNull, bool delegated, bool asyncMethod, bool newThread,
        MultiThreadIoEventLoopGroup group = null)
    {
        const string cipher = "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256";
        Assert.SkipUnless(SslProvider.IsOptionSupported(SslProvider.OPENSSL, OpenSslContextOption.PRIVATE_KEY_METHOD),
            "Private key methods require BoringSSL or AWS-LC.");
        Assert.True(SslProvider.IsOptionSupported(SslProvider.OPENSSL, OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD));
        Assert.SkipUnless(OpenSsl.IsCipherSuiteAvailable(cipher), "Unsupported cipher: " + cipher);

        var token = TestContext.Current.CancellationToken;
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
                .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var certificate = bundle.GetCertificate();
        using var key = (RSA)bundle.GetKeyPair();
        using var factory = OpenSslX509KeyManagerFactory.NewKeyless(certificate);
        var signer = new Signer(key, certificate)
        {
            ReturnNull = returnNull,
            Failure = fail && !returnNull ? new CryptographicException() : null
        };

        group ??= fixture.Group;
        SslContext server = null;
        SslContext client = null;
        IChannel sc = null;
        IChannel cc = null;
        try
        {
            var builder = SslContextBuilder.ForServer(factory).SslProvider(SslProvider.OPENSSL)
                    .Ciphers([cipher]).Protocols(SslProtocols.TLS_v1_2);
            server = asyncMethod
                ? builder.Option(OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD,
                    new OpenSslPrivateKeyMethodAdapter(signer, newThread)).Build()
                : builder.Option(OpenSslContextOption.PRIVATE_KEY_METHOD, signer).Build();
            // Schannel has no per-connection cipher policy. The server allows only this suite.
            client = SslContextBuilder.ForClient().SslProvider(SslProvider.JDK)
                    .Ciphers(OperatingSystem.IsWindows() ? null : [cipher]).Protocols(SslProtocols.TLS_v1_2)
                    .TrustManager(InsecureTrustManagerFactory.INSTANCE).Build();
            var serverHandler = delegated
                ? server.NewHandler(UnpooledByteBufAllocator.Default, new DelegateExecutor())
                : server.NewHandler(UnpooledByteBufAllocator.Default);
            var clientHandler = client.NewHandler(UnpooledByteBufAllocator.Default, "localhost", 443);
            var sb = new ServerBootstrap();
            sb.Group(group).Channel<LocalServerChannel>();
            sb.ChildHandler(new ActionChannelInitializer<IChannel>(ch => ch.Pipeline().AddLast(serverHandler)));
            sc = await sb.BindAsync(new LocalAddress(typeof(OpenSslPrivateKeyMethodTest)), token);

            var cb = new Bootstrap();
            cb.Group(group).Channel<LocalChannel>();
            cb.Handler(clientHandler);
            cc = await cb.ConnectAsync(sc.LocalAddress(), token);
            var timeout = TimeSpan.FromSeconds(5);
            if (fail)
            {
                var clientCause = await Record.ExceptionAsync(() => clientHandler.HandshakeTask().WaitAsync(timeout, token));
                Assert.NotNull(clientCause);
                Assert.True(clientHandler.HandshakeTask().IsFaulted);
                await Assert.ThrowsAnyAsync<AuthenticationException>(() => serverHandler.HandshakeTask().WaitAsync(timeout, token));
            }
            else
            {
                await clientHandler.HandshakeTask().WaitAsync(timeout, token);
                await serverHandler.HandshakeTask().WaitAsync(timeout, token);
                Assert.Equal(cipher, clientHandler.Engine().NegotiatedCipherSuite.ToString());
            }

            Assert.True(signer.Called);
            if (delegated || (asyncMethod && newThread))
            {
                Assert.Equal(nameof(DelegateExecutor), signer.SigningThread.Name);
            }
        }
        finally
        {
            if (cc != null)
            {
                await cc.CloseAsync(token);
            }

            if (sc != null)
            {
                await sc.CloseAsync(token);
            }

            ReferenceCountUtil.Release(client);
            ReferenceCountUtil.Release(server);
        }
    }

    [Fact]
    public void PrivateKeyMethodsAreMutuallyExclusive()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var signer = new Signer(null, null);
        foreach (var provider in new[] { SslProvider.OPENSSL, SslProvider.OPENSSL_REFCNT })
        {
            var builder = SslContextBuilder.ForClient().SslProvider(provider)
                    .Option(OpenSslContextOption.PRIVATE_KEY_METHOD, signer)
                    .Option(OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD, new OpenSslPrivateKeyMethodAdapter(signer, false));
            Assert.Throws<ArgumentException>(() => builder.Build());
        }
    }

    [Fact]
    public void UnsupportedProviderRejectsPrivateKeyMethod()
    {
        Assert.False(SslProvider.IsOptionSupported(SslProvider.JDK, OpenSslContextOption.PRIVATE_KEY_METHOD));
        Assert.False(SslProvider.IsOptionSupported(SslProvider.JDK, OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD));
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        Assert.SkipUnless(!SSLContext.SupportsPrivateKeyMethod(), "Native private key methods available.");

        foreach (var provider in new[] { SslProvider.OPENSSL, SslProvider.OPENSSL_REFCNT })
        {
            Assert.False(SslProvider.IsOptionSupported(provider, OpenSslContextOption.PRIVATE_KEY_METHOD));
            var builder = SslContextBuilder.ForClient().SslProvider(provider)
                    .Option(OpenSslContextOption.PRIVATE_KEY_METHOD, new Signer(null, null));
            Assert.Throws<NotSupportedException>(() => builder.Build());

            Assert.False(SslProvider.IsOptionSupported(provider, OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD));
            var asyncBuilder = SslContextBuilder.ForClient().SslProvider(provider)
                    .Option(OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD,
                        new OpenSslPrivateKeyMethodAdapter(new Signer(null, null), false));
            Assert.Throws<NotSupportedException>(() => asyncBuilder.Build());
        }
    }

    [Theory]
    [InlineData(false, 256)]
    [InlineData(true, 256)]
    [InlineData(false, 255)]
    [InlineData(true, 255)]
    public void PrivateKeyCallbackTable(bool delegated, int capacity)
    {
        WithEngine((context, engine, signer, key) =>
        {
            var state = context.Ctx.State;
            state.PrivateKeyMethod = new ReferenceCountedOpenSslContext.PrivateKeyMethod(state.Engines, signer);
            SSLContext.SetUseTasks(context.Ctx, delegated);
            var pointer = engine.SslPointer();
            var table = SSLPrivateKeyMethod.Address;
            var sign = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.SignCallback>(Marshal.ReadIntPtr(table));
            var complete = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.CompleteCallback>(
                Marshal.ReadIntPtr(table, 2 * IntPtr.Size));
            byte[] input = RandomNumberGenerator.GetBytes(64);
            var buffer = Marshal.AllocHGlobal(256);
            try
            {
                Marshal.Copy(input, 0, buffer, input.Length);
                int status = sign(pointer, buffer, out nuint length, (nuint)capacity, SSL_SIGN_RSA_PSS_RSAE_SHA256,
                    buffer, (nuint)input.Length);
                if (delegated)
                {
                    Assert.False(signer.Called);
                    Assert.Equal(SSLPrivateKeyMethod.Retry, status);
                    Assert.Equal(SSLPrivateKeyMethod.Retry, complete(pointer, buffer, out length, (nuint)capacity));
                    var connection = state.Engines.Get(pointer);
                    var task = SSL.GetTask(connection);
                    Assert.NotNull(task);
                    Assert.Null(SSL.GetTask(connection));
                    var thread = new Thread(task.Run) { IsBackground = true };
                    thread.Start();
                    Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
                    Assert.Same(thread, signer.SigningThread);
                    status = complete(pointer, buffer, out length, (nuint)capacity);
                    Assert.Null(connection.State.Task);
                }

                Assert.True(signer.Called);
                if (capacity < 256)
                {
                    Assert.Equal(SSLPrivateKeyMethod.Failure, status);
                    Assert.Equal((nuint)0, length);
                    return;
                }

                Assert.Equal(SSLPrivateKeyMethod.Success, status);
                Assert.Equal((nuint)256, length);
                byte[] signature = new byte[256];
                Marshal.Copy(buffer, signature, 0, signature.Length);
                Assert.True(key.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecryptFailureStaysOnHandshake(bool delegated)
    {
        WithEngine((context, engine, signer, key) =>
        {
            var state = context.Ctx.State;
            state.PrivateKeyMethod = new ReferenceCountedOpenSslContext.PrivateKeyMethod(state.Engines, signer);
            SSLContext.SetUseTasks(context.Ctx, delegated);
            var pointer = engine.SslPointer();
            var connection = state.Engines.Get(pointer);
            var table = SSLPrivateKeyMethod.Address;
            var decrypt = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.DecryptCallback>(
                Marshal.ReadIntPtr(table, IntPtr.Size));
            var buffer = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(buffer, 1);
                int status = decrypt(pointer, buffer, out nuint length, 1, buffer, 1);
                if (delegated)
                {
                    Assert.Equal(SSLPrivateKeyMethod.Retry, status);
                    SSL.GetTask(connection).Run();
                    var complete = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.CompleteCallback>(
                        Marshal.ReadIntPtr(table, 2 * IntPtr.Size));
                    status = complete(pointer, buffer, out length, 1);
                }

                Assert.Equal(SSLPrivateKeyMethod.Failure, status);
                Assert.Equal((nuint)0, length);
                Assert.IsType<NotSupportedException>(connection.PendingException);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        });
    }

    private sealed class PendingDecrypt : IOpenSslAsyncPrivateKeyMethod
    {
        internal readonly TaskCompletionSource<byte[]> Result =
            new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[] Input;
        internal int Calls;

        public Task<byte[]> Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input)
        {
            throw new NotSupportedException();
        }

        public Task<byte[]> Decrypt(IOpenSslEngine engine, byte[] input)
        {
            Calls++;
            Input = input;
            return Result.Task;
        }
    }

    // Exercise the tcnative complete callback directly. ECDHE handshakes use only sign.
    [Theory]
    [InlineData(true, 2, false)]
    [InlineData(false, 2, false)]
    [InlineData(true, 1, false)]
    [InlineData(true, 2, true)]
    public async Task CompletePendingDecrypt(bool useTasks, int capacity, bool cancel)
    {
        Assert.SkipUnless(SslProvider.IsOptionSupported(SslProvider.OPENSSL_REFCNT,
            OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD), "Requires native private key methods.");
        var method = new PendingDecrypt();
        var context = (ReferenceCountedOpenSslClientContext)SslContextBuilder.ForClient()
                .SslProvider(SslProvider.OPENSSL_REFCNT)
                .Option(OpenSslContextOption.USE_TASKS, useTasks)
                .Option(OpenSslContextOption.ASYNC_PRIVATE_KEY_METHOD, method).Build();
        try
        {
            var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
            IntPtr buffer = Marshal.AllocHGlobal(2);
            try
            {
                var pointer = engine.SslPointer();
                var connection = context.Ctx.State.Engines.Get(pointer);
                var table = SSLPrivateKeyMethod.Address;
                var decrypt = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.DecryptCallback>(
                    Marshal.ReadIntPtr(table, IntPtr.Size));
                var complete = Marshal.GetDelegateForFunctionPointer<SSLPrivateKeyMethod.CompleteCallback>(
                    Marshal.ReadIntPtr(table, 2 * IntPtr.Size));
                Marshal.WriteByte(buffer, 42);
                Assert.Equal(SSLPrivateKeyMethod.Retry, decrypt(pointer, buffer, out nuint length, (nuint)capacity, buffer, 1));
                Assert.Equal((nuint)0, length);
                Marshal.WriteByte(buffer, 0);
                Assert.Equal(useTasks ? 0 : 1, method.Calls);

                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var task = SSL.GetTask(connection);
                Assert.NotNull(task);
                Assert.Null(SSL.GetTask(connection));
                task.Run(done.SetResult);
                Assert.Equal(1, method.Calls);
                Assert.Equal(new byte[] { 42 }, method.Input);
                Assert.Equal(SSLPrivateKeyMethod.Retry, complete(pointer, buffer, out length, (nuint)capacity));
                Assert.Equal((nuint)0, length);
                Assert.False(done.Task.IsCompleted);

                if (cancel)
                {
                    method.Result.SetCanceled(new CancellationToken(canceled: true));
                }
                else
                {
                    method.Result.SetResult([11, 12]);
                }

                await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                int status = complete(pointer, buffer, out length, (nuint)capacity);
                Assert.Equal(1, method.Calls);
                Assert.Null(connection.State.Task);
                if (cancel || capacity < 2)
                {
                    Assert.Equal(SSLPrivateKeyMethod.Failure, status);
                    Assert.Equal((nuint)0, length);
                    Assert.Equal(0, Marshal.ReadByte(buffer));
                }
                else
                {
                    Assert.Equal(SSLPrivateKeyMethod.Success, status);
                    Assert.Equal((nuint)2, length);
                    Assert.Equal(11, Marshal.ReadByte(buffer));
                    Assert.Equal(12, Marshal.ReadByte(buffer, 1));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                engine.Release();
            }
        }
        finally
        {
            context.Release();
        }
    }

    private sealed class DelegateExecutor : IExecutor
    {
        public void Execute(Action command)
        {
            new Thread(() => command()) { IsBackground = true, Name = nameof(DelegateExecutor) }.Start();
        }
    }

    private sealed class OpenSslPrivateKeyMethodAdapter(IOpenSslPrivateKeyMethod method, bool newThread)
        : IOpenSslAsyncPrivateKeyMethod
    {
        public Task<byte[]> Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input)
        {
            return Invoke(() => method.Sign(engine, signatureAlgorithm, input));
        }

        public Task<byte[]> Decrypt(IOpenSslEngine engine, byte[] input)
        {
            return Invoke(() => method.Decrypt(engine, input));
        }

        private Task<byte[]> Invoke(Func<byte[]> operation)
        {
            var promise = new TaskCompletionSource<byte[]>();
            void Complete()
            {
                try
                {
                    if (newThread)
                    {
                        Thread.Sleep(Random.Shared.Next(100, 500));
                    }

                    promise.SetResult(operation());
                }
                catch (Exception cause)
                {
                    promise.SetException(cause);
                }
            }

            if (newThread)
            {
                new DelegateExecutor().Execute(Complete);
            }
            else
            {
                Complete();
            }

            return promise.Task;
        }
    }

    private sealed class Signer(RSA key, X509Certificate2 certificate) : IOpenSslPrivateKeyMethod
    {
        internal Thread SigningThread;
        internal bool Called;
        internal bool ReturnNull;
        internal Exception Failure;

        public byte[] Sign(IOpenSslEngine engine, int signatureAlgorithm, byte[] input)
        {
            SigningThread = Thread.CurrentThread;
            Called = true;
            if (Failure != null)
            {
                throw Failure;
            }

            if (ReturnNull)
            {
                return null;
            }

            using var local = Assert.Single(engine.GetSession().GetLocalCertificates());
            Assert.Equal(certificate.GetPublicKey(), local.GetPublicKey());
            var padding = signatureAlgorithm switch
            {
                SSL_SIGN_RSA_PKCS1_SHA256 => RSASignaturePadding.Pkcs1,
                SSL_SIGN_RSA_PSS_RSAE_SHA256 => RSASignaturePadding.Pss,
                _ => throw new InvalidOperationException("Unexpected signature algorithm " + signatureAlgorithm)
            };
            return key.SignData(input, HashAlgorithmName.SHA256, padding);
        }

        public byte[] Decrypt(IOpenSslEngine engine, byte[] input)
        {
            throw new NotSupportedException();
        }
    }

    private static void WithEngine(Action<ReferenceCountedOpenSslServerContext, ReferenceCountedOpenSslEngine,
        Signer, RSA> test)
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL unavailable.");
        var bundle = new CertificateBuilder().Rsa2048().Subject("cn=localhost")
                .SetIsCertificateAuthority(true).BuildSelfSigned();
        using var certificate = bundle.GetCertificate();
        using var key = (RSA)bundle.GetKeyPair();
        using var factory = OpenSslX509KeyManagerFactory.NewKeyless(certificate);
        var context = (ReferenceCountedOpenSslServerContext)SslContextBuilder.ForServer(factory)
                .SslProvider(SslProvider.OPENSSL_REFCNT).Build();
        try
        {
            var engine = context.NewEngine(UnpooledByteBufAllocator.Default);
            try
            {
                var provider = context.SessionContext().KeyMaterialProvider;
                var material = provider.ChooseKeyMaterial(UnpooledByteBufAllocator.Default, SingleKeyManager.Alias);
                try
                {
                    engine.SetKeyMaterial(material);
                }
                finally
                {
                    material.Release();
                }

                test(context, engine, new Signer(key, certificate), key);
            }
            finally
            {
                engine.Release();
            }
        }
        finally
        {
            context.Release();
        }
    }

    [Theory]
    [InlineData(SSL_SIGN_RSA_PKCS1_SHA256)]
    [InlineData(SSL_SIGN_RSA_PSS_RSAE_SHA256)]
    public void SignWithMappedEngine(int scheme)
    {
        WithEngine((context, engine, signer, key) =>
        {
            var method = new ReferenceCountedOpenSslContext.PrivateKeyMethod(context.Ctx.State.Engines, signer);
            byte[] input = RandomNumberGenerator.GetBytes(64);
            byte[] signature = method.Sign(engine.SslPointer(), scheme, input);
            Assert.True(signer.Called);
            Assert.True(key.VerifyData(input, signature, HashAlgorithmName.SHA256,
                scheme == SSL_SIGN_RSA_PKCS1_SHA256 ? RSASignaturePadding.Pkcs1 : RSASignaturePadding.Pss));
            Assert.Throws<AuthenticationException>(() => method.Sign(IntPtr.Zero, scheme, input));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreserveSigningFailure(bool returnNull)
    {
        WithEngine((context, engine, signer, _) =>
        {
            var method = new ReferenceCountedOpenSslContext.PrivateKeyMethod(context.Ctx.State.Engines, signer);
            signer.ReturnNull = returnNull;
            signer.Failure = returnNull ? null : new CryptographicException();
            var cause = Assert.Throws<CryptographicException>(() =>
                method.Sign(engine.SslPointer(), SSL_SIGN_RSA_PKCS1_SHA256, [1]));
            Assert.Same(cause, context.Ctx.State.Engines.Get(engine.SslPointer()).PendingException);
            if (!returnNull)
            {
                Assert.Same(signer.Failure, cause);
            }
        });
    }
}
