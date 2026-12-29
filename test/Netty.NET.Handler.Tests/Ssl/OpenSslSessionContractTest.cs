using System;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

// Differential checks against the session objects in netty-4.2.21.Final.
public class OpenSslSessionContractTest
{
    [Fact]
    public void SessionIdUsesJavaByteSemantics()
    {
        var id = new OpenSslSessionId([0, 127, 128, 255]);
        byte[] copy = id.CloneBytes();
        Assert.Equal(id, new OpenSslSessionId(copy));

        copy[0] = 1;
        Assert.NotEqual(id, new OpenSslSessionId(copy));
        Assert.Equal("OpenSslSessionId{id=[0, 127, -128, -1]}", id.ToString());
        Assert.Equal(1041599, id.GetHashCode());
        Assert.Equal(-172384639, new OpenSslSessionId([255, 255, 255, 255, 255, 255, 255, 255]).GetHashCode());
        var missing = new OpenSslSessionId(null);
        Assert.Equal(0, missing.GetHashCode());
        Assert.Equal("OpenSslSessionId{id=null}", missing.ToString());
        Assert.NotEqual(missing, OpenSslSessionId.NULL_ID);
        Assert.Equal(1, OpenSslSessionId.NULL_ID.GetHashCode());
        Assert.Equal(new OpenSslSessionId([]), OpenSslSessionId.NULL_ID);
    }

    [Fact]
    public void TicketKeyCopiesInputsAndOutputs()
    {
        byte[] name = new byte[16];
        byte[] hmac = new byte[16];
        byte[] aes = new byte[16];
        name[0] = 42;
        hmac[0] = 43;
        aes[0] = 44;

        var key = new OpenSslSessionTicketKey(name, hmac, aes);
        var native = new SessionTicketKey(name, hmac, aes);
        name[0] = hmac[0] = aes[0] = 0;
        key.Name()[0] = key.HmacKey()[0] = key.AesKey()[0] = 0;

        Assert.Equal(48, OpenSslSessionTicketKey.TICKET_KEY_SIZE);
        Assert.Equal(42, key.Name()[0]);
        Assert.Equal(43, key.HmacKey()[0]);
        Assert.Equal(44, key.AesKey()[0]);
        Assert.Same(name, native.name);
        Assert.Same(hmac, native.hmacKey);
        Assert.Same(aes, native.aesKey);
        Assert.NotSame(name, native.GetName());
        Assert.NotSame(hmac, native.GetHmacKey());
        Assert.NotSame(aes, native.GetAesKey());
    }

    [Fact]
    public void TicketKeyValidatesEachLengthInOrder()
    {
        byte[] valid = new byte[16];
        byte[] invalid = new byte[15];

        Assert.Equal("Length of name should be 16",
            Assert.Throws<ArgumentException>(() => new OpenSslSessionTicketKey(invalid, valid, valid)).Message);
        Assert.Equal("Length of hmacKey should be 16",
            Assert.Throws<ArgumentException>(() => new OpenSslSessionTicketKey(valid, invalid, valid)).Message);
        Assert.Equal("Length of aesKey should be 16",
            Assert.Throws<ArgumentException>(() => new OpenSslSessionTicketKey(valid, valid, invalid)).Message);
    }
}
