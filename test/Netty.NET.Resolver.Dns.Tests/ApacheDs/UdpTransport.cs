// Test fixture adapted from org.apache.directory.server.protocol.shared.transport.UdpTransport of apacheds-protocol-shared 2.0.0.AM27, with the AbstractTransport state it inherits.
// https://github.com/apache/directory-server/blob/2.0.0.AM27/protocol-shared/src/main/java/org/apache/directory/server/protocol/shared/transport/UdpTransport.java

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Netty.NET.Common.Concurrent;
using Netty.NET.Resolver;

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

/**
 * The Transport instance for UDP based protocols.
 */
public class UdpTransport : ITransport
{
    private static readonly DefaultNameResolver NAME_RESOLVER = new DefaultNameResolver(ImmediateEventExecutor.INSTANCE);

    /** The server address */
    private string address;

    /** The service's port */
    private int port = -1;

    /** The IoAcceptor used to accept requests */
    protected IIoAcceptor acceptor;

    /**
     * Creates an instance of the UdpTransport class
     * @param address The address
     * @param udpPort The port
     */
    public UdpTransport(string address, int udpPort)
    {
        this.address = address;
        this.port = udpPort;
        this.acceptor = CreateAcceptor(address, udpPort);
    }

    /**
     * Initialize the Acceptor if needed
     */
    public void Init()
    {
        acceptor = CreateAcceptor(GetAddress(), GetPort());
    }

    public string GetAddress()
    {
        return address;
    }

    public int GetPort()
    {
        return port;
    }

    /**
     * @return The associated DatagramAcceptor
     */
    public IDatagramAcceptor GetAcceptor()
    {
        if ((acceptor != null) && acceptor.IsDisposed())
        {
            acceptor = CreateAcceptor(GetAddress(), GetPort());
        }

        return acceptor == null ? null : (IDatagramAcceptor)acceptor;
    }

    IIoAcceptor ITransport.GetAcceptor()
    {
        return GetAcceptor();
    }

    /**
     * Helper method to create an IoAcceptor
     */
    private IIoAcceptor CreateAcceptor(string address, int port)
    {
        NioDatagramAcceptor acceptor = new NioDatagramAcceptor();

        EndPoint socketAddress = null;

        // The address can be null here, if one want to connect using the wildcard address
        if (address == null)
        {
            // Create a socket listening on the wildcard address
            socketAddress = new IPEndPoint(IPAddress.Any, port);
        }
        else
        {
            socketAddress = NewInetSocketAddress(address, port);
        }

        acceptor.SetDefaultLocalAddress(socketAddress);

        return acceptor;
    }

    private static EndPoint NewInetSocketAddress(string hostname, int port)
    {
        try
        {
            return new IPEndPoint(NAME_RESOLVER.ResolveAsync(hostname).GetAwaiter().GetResult(), port);
        }
        catch (SocketException)
        {
            return new DnsEndPoint(hostname, port);
        }
    }

    public override string ToString()
    {
        return "UdpTransport" + "[<" + address + ':' + port.ToString(CultureInfo.InvariantCulture) +
               ">], backlog=0, nbThreads = 0]";
    }
}
