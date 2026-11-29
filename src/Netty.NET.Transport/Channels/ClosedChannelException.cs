using System;
using System.IO;

namespace Netty.NET.Transport.Channels;

/// <summary>
/// CLR counterpart of <c>java.nio.channels.ClosedChannelException</c>, which Netty throws and extends.
/// </summary>
// The JDK type is an IOException thrown when an I/O operation is invoked on a closed channel and has only a
// no-argument constructor (no message).
public class ClosedChannelException : IOException
{
    public ClosedChannelException() : base(null, null)
    {
    }

    protected ClosedChannelException(Exception cause) : base(null, cause)
    {
    }
}
