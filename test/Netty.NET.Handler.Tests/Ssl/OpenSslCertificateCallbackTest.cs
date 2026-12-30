using System;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Tests.Ssl.OpenSslByteBufferHandshakeTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslCertificateCallbackTest
{
    private sealed class Selection : ICertificateCallback
    {
        internal int Calls;
        internal Exception Failure;
        internal byte[] Types;
        internal byte[][] Issuers;

        public void Handle(SSL.Connection ssl, byte[] keyTypeBytes, byte[][] asn1DerEncodedPrincipals)
        {
            Calls++;
            Types = keyTypeBytes;
            Issuers = asn1DerEncodedPrincipals;
            if (Failure != null)
            {
                throw Failure;
            }

            SetKeyMaterial(ssl);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ServerSelectionRetriesOnlyForDelegatedTasks(bool delegated, bool fail)
    {
        Assert.SkipUnless(LibSsl.IsLoaded(), "OpenSSL 3 libssl is unavailable.");

        using SSLContext serverCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_SERVER);
        using SSLContext clientCtx = SSLContext.Make(SSL.SSL_PROTOCOL_ALL, SSL.SSL_MODE_CLIENT);
        var replaced = new Selection();
        var selection = new Selection { Failure = fail ? new InvalidOperationException("selection") : null };
        SSLContext.SetUseTasks(serverCtx, delegated);
        SSLContext.SetCertificateCallback(serverCtx, replaced);
        SSLContext.SetCertificateCallback(serverCtx, selection);

        using SSL.Connection client = SSL.NewSSL(clientCtx, false);
        using SSL.Connection server = SSL.NewSSL(serverCtx, true);
        ByteBufferBio clientBio = SSL.BioNewByteBuffer(client, 65536);
        ByteBufferBio serverBio = SSL.BioNewByteBuffer(server, 65536);
        Memory<byte> empty = new byte[1].AsMemory(0, 0);
        Assert.False(DoHandshake(client, clientBio, ref empty));
        Memory<byte> request = OpenSslByteBufferHandshakeTest.Flush(clientBio);
        SSL.BioSetByteBuffer(serverBio, request, request.Length, false);
        try
        {
            if (delegated)
            {
                Assert.Equal(SSL.SSL_ERROR_WANT_X509_LOOKUP, SSL.GetError(server, SSL.DoHandshake(server)));
                SSLTask task = SSL.GetTask(server);
                Assert.NotNull(task);
                Assert.Null(SSL.GetTask(server));
                Assert.Equal(SSL.SSL_ERROR_WANT_X509_LOOKUP, SSL.GetError(server, SSL.DoHandshake(server)));
                Assert.Equal(0, selection.Calls);
                task.Run();
                task.Run();
                Assert.True(task.Complete);
                Assert.Equal(fail ? 0 : 1, task.ReturnValue);
            }

            if (fail && !delegated)
            {
                Assert.Same(selection.Failure, Assert.Throws<InvalidOperationException>(() => SSL.DoHandshake(server)));
            }
            else
            {
                int result = SSL.DoHandshake(server);
                Assert.Equal(fail ? 1 : SSL.SSL_ERROR_WANT_READ, SSL.GetError(server, result));
            }

            Assert.Equal(0, replaced.Calls);
            Assert.Equal(1, selection.Calls);
            Assert.Null(selection.Types);
            Assert.Null(selection.Issuers);
            Assert.Null(SSL.GetTask(server));
        }
        finally
        {
            SSL.BioClearByteBuffer(serverBio);
            SSL.ClearError();
        }
    }
}
