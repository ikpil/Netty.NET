// Test fixture adapted from org.apache.directory.server.dns.DnsServer of apacheds-protocol-dns 2.0.0.AM27, with the transport members of its base classes DirectoryBackedService and AbstractProtocolService (apacheds-protocol-shared).
// https://github.com/apache/directory-server/blob/2.0.0.AM27/protocol-dns/src/main/java/org/apache/directory/server/dns/DnsServer.java

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Netty.NET.Common.Internal.Logging;

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

/**
 * Contains the configuration parameters for the DNS protocol provider.
 */
public class DnsServer
{
    /** logger for this class */
    private static readonly IInternalLogger LOG = InternalLoggerFactory.GetInstance(typeof(DnsServer));

    /** The default service name. */
    private const string SERVICE_NAME_DEFAULT = "ApacheDS DNS Service";

    /** The service transports. We may have more than one */
    protected ISet<ITransport> transports = new HashSet<ITransport>();

    /**
     * Creates a new instance of DnsConfiguration.
     */
    public DnsServer()
    {
    }

    /**
     * @throws IOException if we cannot bind to the specified ports
     */
    public virtual void Start()
    {
        throw new NotSupportedException(
            "DnsServer.start() reads the records from an LDAP directory (JndiRecordStoreImpl), which the stand-in " +
            "does not have; override Start() as TestDnsServer does.");
    }

    public virtual void Stop()
    {
        foreach (ITransport transport in GetTransports())
        {
            IIoAcceptor acceptor = transport.GetAcceptor();

            if (acceptor != null)
            {
                acceptor.Dispose();
            }
        }

        LOG.Info("DNS service stopped.");
    }

    /**
     * @return the transport
     */
    public ITransport[] GetTransports()
    {
        return transports.ToArray();
    }

    /**
     * Set the underlying transports
     * @param transports The transports
     */
    public void SetTransports(params ITransport[] transports)
    {
        foreach (ITransport transport in transports)
        {
            this.transports.Add(transport);

            if (transport.GetAcceptor() == null)
            {
                transport.Init();
            }
        }
    }

    public override string ToString()
    {
        StringBuilder sb = new StringBuilder();

        sb.Append("DNSServer[").Append(SERVICE_NAME_DEFAULT).Append("], listening on :").Append('\n');

        foreach (ITransport transport in GetTransports())
        {
            sb.Append("    ").Append(transport).Append('\n');
        }

        return sb.ToString();
    }
}
