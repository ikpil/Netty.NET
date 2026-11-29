// Test fixture adapted from org.apache.mina.transport.socket.DatagramSessionConfig of Apache MINA 2.2.3.
// https://github.com/apache/mina/blob/2.2.3/mina-core/src/main/java/org/apache/mina/transport/socket/DatagramSessionConfig.java

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

public interface IDatagramSessionConfig
{
    /**
     * @return <tt>true</tt> if SO_REUSEADDR is enabled.
     */
    bool IsReuseAddress();

    /**
     * @param reuseAddress Tells if SO_REUSEADDR is enabled or disabled
     */
    void SetReuseAddress(bool reuseAddress);

    /**
     * @return the size of the read buffer that I/O processor allocates
     * per each read.
     */
    int GetReadBufferSize();

    /**
     * Sets the size of the read buffer that I/O processor allocates
     * per each read.
     *
     * @param readBufferSize The size of the read buffer
     */
    void SetReadBufferSize(int readBufferSize);
}
