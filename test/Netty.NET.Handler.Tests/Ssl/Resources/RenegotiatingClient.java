import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.net.SocketTimeoutException;
import java.security.KeyStore;
import java.security.cert.CertificateFactory;
import java.util.Base64;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManagerFactory;

// SslStream cannot initiate renegotiation as a client. Use the JDK peer from OpenSslRenegotiateTest.
class RenegotiatingClient {
    public static void main(String[] args) throws Exception {
        KeyStore store = KeyStore.getInstance(KeyStore.getDefaultType());
        store.load(null, null);
        store.setCertificateEntry("server", CertificateFactory.getInstance("X.509")
                .generateCertificate(new ByteArrayInputStream(Base64.getDecoder().decode(args[1]))));
        TrustManagerFactory trust = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm());
        trust.init(store);
        SSLContext context = SSLContext.getInstance("TLS");
        context.init(null, trust.getTrustManagers(), null);

        try (SSLSocket client = (SSLSocket) context.getSocketFactory()
                .createSocket("127.0.0.1", Integer.parseInt(args[0]))) {
            client.setEnabledProtocols(new String[] { "TLSv1.2" });
            client.setSoTimeout(15000);
            client.startHandshake();
            System.out.println("ready");
            client.addHandshakeCompletedListener(event -> System.out.println("unexpected second handshake"));

            // The second startHandshake sends ClientHello. Read to process the server's response.
            client.startHandshake();
            try {
                if (client.getInputStream().read() != -1) {
                    throw new AssertionError("Unexpected application data");
                }
            } catch (SocketTimeoutException timeout) {
                throw timeout;
            } catch (IOException rejected) {
                // Depending on the provider, the peer sends a fatal alert or closes the connection.
            }
            System.out.println("rejected");
        }
    }
}
