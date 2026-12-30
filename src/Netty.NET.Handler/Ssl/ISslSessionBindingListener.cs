namespace Netty.NET.Handler.Ssl;

internal interface ISslSessionBindingListener
{
    void ValueBound(SslSessionBindingEvent evt);

    void ValueUnbound(SslSessionBindingEvent evt);
}

internal sealed record SslSessionBindingEvent(ExtendedOpenSslSession Session, string Name)
{
    internal object Source => Session;
}
