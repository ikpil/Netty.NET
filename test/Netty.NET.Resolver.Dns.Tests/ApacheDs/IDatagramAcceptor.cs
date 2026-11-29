// Test fixture adapted from org.apache.mina.transport.socket.DatagramAcceptor of Apache MINA 2.2.3.
// https://github.com/apache/mina/blob/2.2.3/mina-core/src/main/java/org/apache/mina/transport/socket/DatagramAcceptor.java

using System.Net;

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

public interface IDatagramAcceptor : IIoAcceptor
{
    /**
     * Returns the local InetSocketAddress which is bound currently.
     * This method overrides the {@link IoAcceptor#getLocalAddress()} method.
     */
    new IPEndPoint GetLocalAddress();

    /**
     * Sets the default local InetSocketAddress to bind when no argument is specified in
     * {@link #bind()} method.
     *
     * @param localAddress The local address
     */
    void SetDefaultLocalAddress(EndPoint localAddress);

    /**
     * @return the default Datagram configuration of the new {@link IoSession}s
     * created by this service.
     */
    IDatagramSessionConfig GetSessionConfig();
}
