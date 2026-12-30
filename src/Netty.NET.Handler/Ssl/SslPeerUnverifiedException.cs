using System.Security.Authentication;

namespace Netty.NET.Handler.Ssl;

internal sealed class SslPeerUnverifiedException : AuthenticationException
{
    internal SslPeerUnverifiedException(string message) : base(message)
    {
    }
}
