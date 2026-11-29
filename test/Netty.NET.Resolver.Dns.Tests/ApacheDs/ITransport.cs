// Test fixture adapted from org.apache.directory.server.protocol.shared.transport.Transport of apacheds-protocol-shared 2.0.0.AM27.
// https://github.com/apache/directory-server/blob/2.0.0.AM27/protocol-shared/src/main/java/org/apache/directory/server/protocol/shared/transport/Transport.java

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

public interface ITransport
{
    /**
     * Initialize the Acceptor if needed
     */
    void Init();

    /**
     * @return The associated Address
     */
    string GetAddress();

    /**
     * Gets the port for this service.
     *
     * @return the port for this service
     */
    int GetPort();

    /**
     * @return The associated IoAcceptor
     */
    IIoAcceptor GetAcceptor();
}
