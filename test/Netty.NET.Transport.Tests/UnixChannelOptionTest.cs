using System;
using System.Collections.Generic;
using System.Net.Sockets;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class UnixChannelOptionTest
{
    [Theory]
    [InlineData(SocketType.Stream, false)]
    [InlineData(SocketType.Stream, true)]
    [InlineData(SocketType.Dgram, false)]
    public void TestIntegerOption(SocketType type, bool listener)
    {
        var (level, optname) = ReuseAddressOption();
        var option = new IntegerUnixChannelOption("INT_OPT", level, optname);
        AbstractChannel channel = NewChannel(type, listener);

        try
        {
            IChannelConfig config = channel.Config();
            Assert.True(config.TryGetOption(option, out int initial));
            Assert.Equal(0, initial);

            Assert.True(config.SetOption(option, 1));
            Assert.True(config.TryGetOption(option, out int enabled));
            Assert.NotEqual(0, enabled);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Theory]
    [InlineData(SocketType.Stream, false)]
    [InlineData(SocketType.Stream, true)]
    [InlineData(SocketType.Dgram, false)]
    public void TestRawOption(SocketType type, bool listener)
    {
        var (level, optname) = ReuseAddressOption();
        var option = new RawUnixChannelOption("RAW_OPT", level, optname, sizeof(int));
        AbstractChannel channel = NewChannel(type, listener);

        try
        {
            IChannelConfig config = channel.Config();
            Assert.True(config.TryGetOption(option, out Memory<byte> disabled));
            Assert.Equal(BitConverter.GetBytes(0), disabled.ToArray());

            Memory<byte> enabled = new byte[sizeof(int) + 2];
            enabled = enabled.Slice(1, sizeof(int));
            BitConverter.TryWriteBytes(enabled.Span, 1);
            Assert.True(config.SetOption(option, enabled));
            Assert.True(config.TryGetOption(option, out Memory<byte> actual));
            Assert.Equal(sizeof(int), actual.Length);
            Assert.False(disabled.Span.SequenceEqual(actual.Span));

            Assert.True(config.SetOptions(new[] { new KeyValuePair<ChannelOption, object>(option, disabled) }));
            Assert.True(config.TryGetOption(option, out Memory<byte> reset));
            Assert.Equal(BitConverter.GetBytes(0), reset.ToArray());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestRawOptionRequiresTheDeclaredLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RawUnixChannelOption("RAW_OPT", 1, 2, 0));
        var option = new RawUnixChannelOption("RAW_OPT", 1, 2, sizeof(int));
        var channel = new NioSocketChannel(AddressFamily.InterNetwork);

        try
        {
            Assert.Throws<ArgumentException>(() => channel.Config().SetOption(option, new Memory<byte>(new byte[3])));
            Assert.Throws<ArgumentException>(() => channel.Config().SetOption(option, new Memory<byte>(new byte[5])));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestUnixOptionPreservesTheCauseAfterSocketClose()
    {
        var (level, optname) = ReuseAddressOption();
        var integer = new IntegerUnixChannelOption("INT_OPT", level, optname);
        var raw = new RawUnixChannelOption("RAW_OPT", level, optname, sizeof(int));
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var channel = new NioSocketChannel(socket);

        try
        {
            IChannelConfig config = channel.Config();
            socket.Dispose();

            var read = Assert.Throws<ChannelException>(() => config.TryGetOption(integer, out _));
            Assert.IsType<ObjectDisposedException>(read.InnerException);
            var write = Assert.Throws<ChannelException>(() => config.SetOption(raw, new Memory<byte>(BitConverter.GetBytes(1))));
            Assert.IsType<ObjectDisposedException>(write.InnerException);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestUnixOptionsAreUnsupportedOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This case exercises the Windows option fallback.");
        var integer = new IntegerUnixChannelOption("INT_OPT", 1, 2);
        var raw = new RawUnixChannelOption("RAW_OPT", 1, 2, sizeof(int));
        var channel = new NioSocketChannel(AddressFamily.InterNetwork);

        try
        {
            IChannelConfig config = channel.Config();
            Assert.False(config.TryGetOption(integer, out _));
            Assert.False(config.TryGetOption(raw, out _));
            Assert.False(config.SetOption(integer, 1));
            Assert.False(config.SetOption(raw, new Memory<byte>(BitConverter.GetBytes(1))));
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    private static AbstractChannel NewChannel(SocketType type, bool listener)
    {
        if (type == SocketType.Dgram)
        {
            return new NioDatagramChannel(AddressFamily.InterNetwork);
        }

        return listener
            ? new NioServerSocketChannel(AddressFamily.InterNetwork)
            : new NioSocketChannel(AddressFamily.InterNetwork);
    }

    private static (int Level, int Optname) ReuseAddressOption()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD(),
            "Native Unix options require Linux, macOS, or FreeBSD.");
        return OperatingSystem.IsLinux() ? (LinuxSocketOptions.SolSocket, 2) : (0xffff, 0x0004);
    }
}
