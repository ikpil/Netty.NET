namespace Netty.NET.Handler.Ssl;

/// <summary>The TLS engine associated with an OpenSSL callback.</summary>
public interface IOpenSslEngine
{
    IOpenSslSession GetSession();
}
