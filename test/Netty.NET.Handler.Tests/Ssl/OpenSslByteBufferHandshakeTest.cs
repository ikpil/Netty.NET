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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Netty.NET.Handler.Ssl.Tcnative;
using Netty.NET.PkiTesting;

namespace Netty.NET.Handler.Tests.Ssl;

// Exercise the handshake and flush loop from tcnative KeyLogCallbackTest independently of key logging.
public class OpenSslByteBufferHandshakeTest
{
    private const int BUFFER_SIZE = 64 * 1024;

    [Theory]
    [InlineData("TLSv1.2", 0x0303)]
    [InlineData("TLSv1.3", 0x0304)]
    public void HandshakeCompletesWithByteBufferBios(string expected, int version)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        if (expected == "TLSv1.2")
        {
            SSLContext.SetOptions(serverCtx, SSL.SSL_OP_NO_TLSV1_3);
            SSLContext.SetOptions(clientCtx, SSL.SSL_OP_NO_TLSV1_3);
        }

        using SSL.Connection client = SSL.NewSSL(clientCtx, false);
        using SSL.Connection server = SSL.NewSSL(serverCtx, true);
        ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, BUFFER_SIZE);
        ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, BUFFER_SIZE);
        SetKeyMaterial(server);

        Memory<byte> clientToServer = new byte[1].AsMemory(0, 0);
        Memory<byte> serverToClient = new byte[1].AsMemory(0, 0);
        bool clientDone = false;
        bool serverDone = false;

        for (int i = 0; i < 10 && !(clientDone && serverDone); i++)
        {
            clientDone = DoHandshake(client, clientBio, ref serverToClient);
            clientToServer = Append(clientToServer, Flush(clientBio));
            serverDone = DoHandshake(server, serverBio, ref clientToServer);
            serverToClient = Append(serverToClient, Flush(serverBio));
        }

        Assert.True(clientDone, "Client handshake did not complete");
        Assert.True(serverDone, "Server handshake did not complete");
        Assert.Equal(expected, SSL.GetVersion(client));
        Assert.Equal(version, SSL.GetVersionInt(client));
        Assert.Equal(version, SSL.GetVersionInt(server));
        Assert.Equal(0, SSL.BioLengthNonApplication(clientBio));
        Assert.Equal(0, SSL.BioLengthNonApplication(serverBio));

        Transfer(client, clientBio, server, serverBio, clientToServer, "client data"u8);
        Transfer(server, serverBio, client, clientBio, serverToClient, "server data"u8);
    }

    private static void Transfer(SSL.Connection sender, ByteBufferBio senderBio,
        SSL.Connection receiver, ByteBufferBio receiverBio, Memory<byte> remaining, ReadOnlySpan<byte> message)
    {
        byte[] output = new byte[BUFFER_SIZE];
        SSL.BioSetByteBuffer(senderBio, output.AsMemory(1), output.Length - 1, true);
        int written;
        try
        {
            Assert.Equal(message.Length, SSL.WriteToSSL(sender, message, message.Length));
            written = output.Length - 1 - SSL.BioLengthByteBuffer(senderBio);
            Assert.True(written > 0);
            Assert.Equal(0, SSL.BioLengthNonApplication(senderBio));
        }
        finally
        {
            SSL.BioClearByteBuffer(senderBio);
        }

        // TLS 1.3 may have queued session tickets after the handshake.
        Memory<byte> input = Append(remaining, output.AsMemory(1, written));
        SSL.BioSetByteBuffer(receiverBio, input, input.Length, false);
        try
        {
            byte[] plaintext = new byte[message.Length + 2];
            Assert.Equal(1, SSL.ReadFromSSL(receiver, plaintext.AsSpan(1), 1));
            Assert.Equal(message.Length - 1, SSL.SslPending(receiver));
            Assert.Equal(message.Length - 1, SSL.ReadFromSSL(receiver, plaintext.AsSpan(2), message.Length - 1));
            Assert.Equal(0, SSL.SslPending(receiver));
            Assert.Equal(0, SSL.BioLengthByteBuffer(receiverBio));
            Assert.Equal(message, plaintext.AsSpan(1, message.Length));
            Assert.Equal(0, plaintext[0]);
            Assert.Equal(0, plaintext[^1]);
        }
        finally
        {
            SSL.BioClearByteBuffer(receiverBio);
        }
    }

    [Fact]
    public void ApplicationDataChecksBufferBoundsBeforeNativeCalls()
    {
        Assert.Equal(0, SSL.SslPending(null));
        Assert.Throws<ArgumentNullException>(() => SSL.WriteToSSL(null, default, -1));
        Assert.Throws<ArgumentNullException>(() => SSL.ReadFromSSL(null, default, -1));
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext ctx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        using SSL.Connection ssl = SSL.NewSSL(ctx, false);
        Assert.Throws<ArgumentNullException>(() => SSL.WriteToSSL(ssl, default, -1));
        Assert.Throws<ArgumentNullException>(() => SSL.ReadFromSSL(ssl, default, -1));
        Assert.Throws<ArgumentException>(() => SSL.WriteToSSL(ssl, new byte[1], -1));
        Assert.Throws<ArgumentException>(() => SSL.ReadFromSSL(ssl, new byte[1], -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SSL.WriteToSSL(ssl, new byte[1], 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SSL.ReadFromSSL(ssl, new byte[1], 2));
    }

    private static bool DoHandshake(SSL.Connection ssl, ByteBufferBio bio, ref Memory<byte> input)
    {
        int length = input.Length;
        SSL.BioSetByteBuffer(bio, input, length, false);
        int result = SSL.DoHandshake(ssl);
        input = input.Slice(length - SSL.BioLengthByteBuffer(bio));
        SSL.BioClearByteBuffer(bio);

        if (result == 1)
        {
            return true;
        }

        int error = SSL.GetError(ssl, result);
        if (error != SSL.SSL_ERROR_WANT_READ && error != SSL.SSL_ERROR_WANT_WRITE)
        {
            Assert.Fail("Handshake failed: " + SSL.GetLastError());
        }

        return false;
    }

    private static Memory<byte> Flush(ByteBufferBio bio)
    {
        byte[] output = new byte[BUFFER_SIZE];
        SSL.BioSetByteBuffer(bio, output, output.Length, true);
        int written = SSL.BioFlushByteBuffer(bio);
        SSL.BioClearByteBuffer(bio);
        return output.AsMemory(0, written);
    }

    private static Memory<byte> Append(Memory<byte> remaining, Memory<byte> data)
    {
        int length = remaining.Length + data.Length;
        Memory<byte> buffer = new byte[Math.Max(1, length)];
        remaining.CopyTo(buffer);
        data.CopyTo(buffer.Slice(remaining.Length));
        return buffer.Slice(0, length);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ReadPem(IntPtr bio, IntPtr value, IntPtr callback, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int UsePem(SSL.Connection ssl, IntPtr value);

    // Test fixture until SSL.parseX509Chain, parsePrivateKey and setKeyMaterial are ported.
    private static void SetKeyMaterial(SSL.Connection ssl)
    {
        var freeCertificate = LibCrypto.Bind<LibSsl.Release>("X509_free");
        var freeKey = LibCrypto.Bind<LibSsl.Release>("EVP_PKEY_free");
        var bundle = new CertificateBuilder()
            .Rsa2048()
            .Subject("cn=localhost")
            .SetIsCertificateAuthority(true)
            .BuildSelfSigned();
        using var certificate = bundle.GetCertificate();
        using var privateKey = (AsymmetricAlgorithm)bundle.GetKeyPair();
        IntPtr certBio = IntPtr.Zero;
        IntPtr keyBio = IntPtr.Zero;
        IntPtr cert = IntPtr.Zero;
        IntPtr key = IntPtr.Zero;

        try
        {
            certBio = ToBio(bundle.GetCertificatePEM());
            keyBio = ToBio(bundle.GetPrivateKeyPEM());
            cert = LibCrypto.Bind<ReadPem>("PEM_read_bio_X509")(certBio, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, cert);
            key = LibCrypto.Bind<ReadPem>("PEM_read_bio_PrivateKey")(keyBio, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, key);
            Assert.Equal(1, LibSsl.Bind<UsePem>("SSL_use_certificate")(ssl, cert));
            Assert.Equal(1, LibSsl.Bind<UsePem>("SSL_use_PrivateKey")(ssl, key));
        }
        finally
        {
            freeCertificate(cert);
            freeKey(key);
            SSL.FreeBIO(certBio);
            SSL.FreeBIO(keyBio);
        }
    }

    private static IntPtr ToBio(string pem)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(pem);
        IntPtr bio = SSL.NewMemBIO();
        try
        {
            Assert.Equal(bytes.Length, SSL.BioWrite(bio, bytes, bytes.Length));
            return bio;
        }
        catch
        {
            SSL.FreeBIO(bio);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
