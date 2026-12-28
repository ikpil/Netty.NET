/*
 * Copyright 2015 The Netty Project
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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Netty.NET.Transport.Channels.Sockets;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public abstract class SocketTest : IDisposable
{
    private const int ENAMETOOLONG = 36;
    private readonly Socket _socket;

    protected SocketTest()
    {
        _socket = NewSocket();
    }

    protected abstract Socket NewSocket();

    public void Dispose()
    {
        _socket.Close();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TestKeepAlive()
    {
        Assert.Equal(0, (int)_socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        Assert.NotEqual(0, (int)_socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
    }

    [Fact]
    public void TestTcpNoDelay()
    {
        Assert.False(_socket.NoDelay);
        _socket.NoDelay = true;
        Assert.True(_socket.NoDelay);
    }

    [Fact]
    public void TestReceivedBufferSize()
    {
        const int newSize = 65535;
        Assert.True(_socket.ReceiveBufferSize > 0);
        _socket.ReceiveBufferSize = newSize;
        Assert.True(newSize <= _socket.ReceiveBufferSize);
    }

    [Fact]
    public void TestSendBufferSize()
    {
        const int newSize = 65535;
        Assert.True(_socket.SendBufferSize > 0);
        _socket.SendBufferSize = newSize;
        Assert.True(newSize <= _socket.SendBufferSize);
    }

    [Fact]
    public void TestSoLinger()
    {
        Assert.False(_socket.LingerState.Enabled);
        _socket.LingerState = new LingerOption(true, 10);
        Assert.True(_socket.LingerState.Enabled);
        Assert.Equal(10, _socket.LingerState.LingerTime);
    }

    [Fact]
    public void TestDoubleCloseDoesNotThrow()
    {
        Socket socket = NewSocket();
        socket.Close();
        socket.Close();
    }

    [Fact]
    public void TestTrafficClass()
    {
        const int value = 0x08;
        int? option = UnixSocketOptions.IPv6TrafficClassOption(_socket);
        int level = (int)(option.HasValue ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP);
        int name = option ?? (int)SocketOptionName.TypeOfService;
        UnixSocketOptions.SetInt(_socket, level, name, value);
        Assert.Equal(value, UnixSocketOptions.GetInt(_socket, level, name));
    }

    [Fact]
    public void TestIntOpt()
    {
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
        UnixSocketOptions.SetInt(_socket, Level(), Optname(), 1);
        Assert.NotEqual(0, UnixSocketOptions.GetInt(_socket, Level(), Optname()));
        UnixSocketOptions.SetInt(_socket, Level(), Optname(), 0);
        Assert.Equal(0, UnixSocketOptions.GetInt(_socket, Level(), Optname()));
    }

    [Fact]
    public void TestRawOpt()
    {
        byte[] buffer = BitConverter.GetBytes(1);
        _socket.SetRawSocketOption(Level(), Optname(), buffer);
        byte[] output = new byte[4];
        Assert.Equal(output.Length, _socket.GetRawSocketOption(Level(), Optname(), output));
        Assert.NotEmpty(output);
    }

    protected virtual int Level()
    {
        Assert.Skip("Not supported");
        return 0;
    }

    protected virtual int Optname()
    {
        Assert.Skip("Not supported");
        return 0;
    }

    [Fact]
    public void TestSendToDomainSocketWithTooLongPath()
    {
        byte[] path = Encoding.ASCII.GetBytes("/" + new string('a', 4095));
        using var domainSocket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        SocketException error = Assert.Throws<SocketException>(() =>
            domainSocket.SendTo(new byte[1], SocketFlags.None, LinuxDomainSocket.Address(path)));
        Assert.Equal(ENAMETOOLONG, error.NativeErrorCode);
    }

    [Fact]
    public void TestBindDomainSocketDoesNotRemoveRegularFile()
    {
        string file = Path.GetTempFileName();
        try
        {
            byte[] content = Encoding.ASCII.GetBytes("do not delete");
            File.WriteAllBytes(file, content);
            using (Socket domainSocket = DomainSocketSourceTest.NewSocket())
            {
                Assert.Throws<SocketException>(() => LinuxDomainSocket.Bind(domainSocket, new UnixDomainSocketEndPoint(file)));
            }

            Assert.True(File.Exists(file));
            Assert.Equal(content, File.ReadAllBytes(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TestBindDomainSocketReplacesStaleSocket()
    {
        var address = DomainSocketSourceTest.NewAddress();
        try
        {
            using (Socket first = DomainSocketSourceTest.NewSocket())
            {
                LinuxDomainSocket.Bind(first, address);
            }

            Assert.True(File.Exists(address.ToString()));
            using Socket second = DomainSocketSourceTest.NewSocket();
            LinuxDomainSocket.Bind(second, address);
        }
        finally
        {
            File.Delete(address.ToString());
        }
    }

    [Fact]
    public void TestDeleteDomainSocketFileOnlyDeletesSockets()
    {
        string regular = Path.GetTempFileName();
        var address = DomainSocketSourceTest.NewAddress();
        string path = address.ToString();
        try
        {
            Assert.False(LinuxDomainSocket.DeleteDomainSocketFile(regular));
            Assert.True(File.Exists(regular));
            using (Socket domainSocket = DomainSocketSourceTest.NewSocket())
            {
                LinuxDomainSocket.Bind(domainSocket, address);
            }

            Assert.True(LinuxDomainSocket.DeleteDomainSocketFile(path));
            Assert.False(File.Exists(path));
            Assert.False(LinuxDomainSocket.DeleteDomainSocketFile(path));
        }
        finally
        {
            File.Delete(regular);
            File.Delete(path);
        }
    }

    [Fact]
    public void TestBindDomainSocketWithTrailingSlashDoesNotRemoveSocket()
    {
        var address = DomainSocketSourceTest.NewAddress();
        string path = address.ToString();
        try
        {
            using (Socket first = DomainSocketSourceTest.NewSocket())
            {
                LinuxDomainSocket.Bind(first, address);
            }

            Assert.True(File.Exists(path));
            using (Socket second = DomainSocketSourceTest.NewSocket())
            {
                Assert.Throws<SocketException>(() => LinuxDomainSocket.Bind(second, new UnixDomainSocketEndPoint(path + "/")));
            }

            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TestBindDomainSocketDoesNotRemoveFifo()
    {
        var address = DomainSocketSourceTest.NewAddress();
        string path = address.ToString();
        try
        {
            Mkfifo(path);
            using (Socket domainSocket = DomainSocketSourceTest.NewSocket())
            {
                Assert.Throws<SocketException>(() => LinuxDomainSocket.Bind(domainSocket, address));
            }

            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TestDeleteDomainSocketFileDoesNotDeleteFifo()
    {
        string path = DomainSocketSourceTest.NewAddress().ToString();
        try
        {
            Mkfifo(path);
            Assert.False(LinuxDomainSocket.DeleteDomainSocketFile(path));
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MakeFifo(string path, uint mode);

    private static void Mkfifo(string path)
    {
        Assert.SkipUnless(MakeFifo(path, 0x180) == 0, "mkfifo failed");
    }

    [Fact]
    public void TestBindAbstractDomainSocket()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Abstract sockets require Linux.");
        var address = new UnixDomainSocketEndPoint("\0" + DomainSocketSourceTest.NewAddress());
        using Socket domainSocket = DomainSocketSourceTest.NewSocket();
        LinuxDomainSocket.Bind(domainSocket, address);
    }

    [Fact]
    public void TestConnectDomainSocketWithMaxLengthPath()
    {
        const int max = Native.MAX_SUN_PATH_LEN;
        Assert.True(max >= 100);
        for (int i = 0; i < 100; i++)
        {
            Assert.False(IsConnectPathTooLong(max));
        }

        Assert.True(IsConnectPathTooLong(max + 1));
    }

    private static bool IsConnectPathTooLong(int length)
    {
        byte[] path = Encoding.ASCII.GetBytes("/" + new string('a', length - 1));
        using Socket domainSocket = DomainSocketSourceTest.NewSocket();
        try
        {
            SocketAddress address = LinuxDomainSocket.Address(path);
            if (LinuxSocketOptions.ConnectNative(domainSocket.SafeHandle, address.Buffer.Span.ToArray(), (uint)address.Size) != 0)
            {
                throw new SocketException();
            }

            return false;
        }
        catch (SocketException error)
        {
            return error.NativeErrorCode == ENAMETOOLONG;
        }
    }
}
