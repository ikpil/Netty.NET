using System;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Tests.Ssl.OpenSslSessionCacheTest;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslClientSessionCacheTest
{
    [Fact]
    public void TestSslSessionReuse()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Client.SessionContext();
        Connect(pair, "localhost", 443, false);
        var sessions = cache.GetIds();
        Assert.Single(sessions);
        Connect(pair, "LOCALHOST", 443, true);
        Assert.Equal(sessions, cache.GetIds());
        Connect(pair, "localhost", 8443, false);
        Assert.Equal(2, cache.GetIds().Count);
        cache.SetSessionCacheEnabled(false);
        Assert.Empty(cache.GetIds());
        cache.SetSessionCacheEnabled(true);
        Connect(pair, "localhost", 443, false);
    }

    [Fact]
    public void IgnoreMissingPeerAndRemoveInvalidSession()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Client.SessionContext();
        pair.Connect();
        Assert.Empty(cache.GetIds());
        Connect(pair, "localhost", 443, false);
        var id = Assert.Single(cache.GetIds());
        cache.GetSession(id.CloneBytes()).Invalidate();
        Connect(pair, "localhost", 443, false);
        Assert.False(cache.IsInCache(id));
        Assert.NotEqual(id, Assert.Single(cache.GetIds()));
    }

    [Fact]
    public void ReuseRemainingSessionAfterServerRejectsFirstId()
    {
        Assert.SkipUnless(OpenSsl.IsAvailable(), "OpenSSL 3 unavailable.");
        using var pair = new Contexts();
        var cache = pair.Client.SessionContext();
        Connect(pair, "localhost", 443, false);
        var first = Assert.Single(cache.GetIds());
        pair.Server.SessionContext().RemoveFromCache(first);
        Connect(pair, "localhost", 443, false);
        var sessions = cache.GetIds();
        Assert.Equal(2, sessions.Count);
        Assert.Equal(first, sessions[0]);
        cache.GetSession(first.CloneBytes()).Invalidate();
        Connect(pair, "localhost", 443, true);
        Assert.Equal(sessions[1], Assert.Single(cache.GetIds()));
    }

    private static void Connect(Contexts pair, string host, int port, bool reused)
    {
        using var client = pair.Client.NewConnection(host, port);
        using var server = pair.Server.NewConnection();
        var bios = OpenSslClientContextTest.Handshake(client, server);
        Assert.Equal(reused, SSL.IsSessionReused(client));
        Assert.Equal(reused, SSL.IsSessionReused(server));
        if (!reused)
        {
            client.Session.KeyValueStorage["key"] = "value";
            server.Session.KeyValueStorage["key"] = "value";
        }

        Assert.Equal("value", client.Session.KeyValueStorage["key"]);
        Assert.Equal("value", server.Session.KeyValueStorage["key"]);
        OpenSslByteBufferHandshakeTest.Transfer(client, bios.Client, server, bios.Server,
            Memory<byte>.Empty, [0xa, 0xb, 0xc, 0xd]);
        Assert.Equal(0, SSL.ShutdownSSL(client));
        Assert.Equal(0, SSL.ShutdownSSL(server));
    }
}
