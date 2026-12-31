namespace Netty.NET.Handler.Ssl;

/// <summary>The TLS engine associated with a private key callback.</summary>
public interface IOpenSslEngine
{
    IOpenSslSession GetSession();
}
