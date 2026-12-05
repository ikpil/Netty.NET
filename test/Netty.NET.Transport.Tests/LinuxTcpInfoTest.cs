using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Netty.NET.Transport.Bootstrapping;
using Netty.NET.Transport.Channels;
using Netty.NET.Transport.Channels.Nio;
using Netty.NET.Transport.Channels.Sockets;

namespace Netty.NET.Transport.Tests;

public class LinuxTcpInfoTest
{
    [Fact(Timeout = 10000)]
    public Task TestTcpInfo()
    {
        return WithBoundChannel(channel => AssertTcpInfo0(channel.TcpInfo()), TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 10000)]
    public Task TestTcpInfoReuse()
    {
        return WithBoundChannel(channel =>
        {
            var info = new LinuxTcpInfo();
            Assert.Equal(0, info.State());

            Assert.Same(info, channel.TcpInfo(info));
            AssertTcpInfo0(info);
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void TestTcpInfoDecodesUnsignedCountersAndWindowScales()
    {
        Span<byte> value = stackalloc byte[104];
        var expected = new long[32];
        for (byte i = 0; i < 6; i++)
        {
            value[i] = (byte)(i + 1);
            expected[i] = i + 1;
        }

        value[6] = BitConverter.IsLittleEndian ? (byte)0xa3 : (byte)0x3a;
        value[7] = 0xff;
        expected[6] = 3;
        expected[7] = 10;

        for (int i = 0; i < 24; i++)
        {
            uint counter = 0x80000000u + (uint)i;
            BitConverter.TryWriteBytes(value.Slice(8 + i * sizeof(uint), sizeof(uint)), counter);
            expected[8 + i] = counter;
        }

        var info = new LinuxTcpInfo();
        info.Update(value);

        Assert.Equal(expected, TcpInfoValues(info));
    }

    [Fact]
    public void TestTcpInfoWrapsClosedSocket()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux TCP_INFO.");
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var channel = new NioSocketChannel(socket);

        try
        {
            socket.Dispose();
            var error = Assert.Throws<ChannelException>(() => channel.TcpInfo());
            Assert.IsType<ObjectDisposedException>(error.InnerException);
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    [Fact]
    public void TestTcpInfoRequiresLinux()
    {
        Assert.SkipUnless(!OperatingSystem.IsLinux(), "This case checks the non-Linux fallback.");
        var channel = new NioSocketChannel(AddressFamily.InterNetwork);

        try
        {
            Assert.Throws<PlatformNotSupportedException>(() => channel.TcpInfo());
        }
        finally
        {
            channel.CloseForcibly();
        }
    }

    private static async Task WithBoundChannel(Action<NioSocketChannel> check, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux TCP_INFO.");
        var group = new MultiThreadIoEventLoopGroup(1, NioIoHandler.NewFactory());

        try
        {
            var channel = (NioSocketChannel)await new Bootstrap().Group(group).Channel<NioSocketChannel>()
                .Handler(new ChannelInboundHandlerAdapter()).BindAsync(0, cancellationToken);
            check(channel);
            await channel.CloseAsync(cancellationToken);
        }
        finally
        {
            await group.StopAsync();
        }
    }

    private static void AssertTcpInfo0(LinuxTcpInfo info)
    {
        Assert.NotNull(info);
        Assert.All(TcpInfoValues(info), value => Assert.True(value >= 0));
        Assert.True(info.State() > 0);
    }

    private static long[] TcpInfoValues(LinuxTcpInfo info)
    {
        return
        [
            info.State(), info.CaState(), info.Retransmits(), info.Probes(),
            info.Backoff(), info.Options(), info.SndWscale(), info.RcvWscale(),
            info.Rto(), info.Ato(), info.SndMss(), info.RcvMss(),
            info.Unacked(), info.Sacked(), info.Lost(), info.Retrans(),
            info.Fackets(), info.LastDataSent(), info.LastAckSent(), info.LastDataRecv(),
            info.LastAckRecv(), info.Pmtu(), info.RcvSsthresh(), info.Rtt(),
            info.Rttvar(), info.SndSsthresh(), info.SndCwnd(), info.Advmss(),
            info.Reordering(), info.RcvRtt(), info.RcvSpace(), info.TotalRetrans()
        ];
    }
}
