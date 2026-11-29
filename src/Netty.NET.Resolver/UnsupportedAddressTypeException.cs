using System;

namespace Netty.NET.Resolver;

/// <summary>
/// CLR counterpart of <c>java.nio.channels.UnsupportedAddressTypeException</c>, which the resolver throws.
/// </summary>
public class UnsupportedAddressTypeException : ArgumentException
{
    public UnsupportedAddressTypeException() : base((string)null)
    {
    }
}
