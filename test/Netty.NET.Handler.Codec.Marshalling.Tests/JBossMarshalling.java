import java.io.ByteArrayInputStream;
import java.nio.charset.StandardCharsets;
import java.util.Base64;
import org.jboss.marshalling.Marshaller;
import org.jboss.marshalling.MarshallerFactory;
import org.jboss.marshalling.Marshalling;
import org.jboss.marshalling.MarshallingConfiguration;
import org.jboss.marshalling.Unmarshaller;

class JBossMarshalling {
    public static void main(String[] args) throws Exception {
        MarshallerFactory factory = Marshalling.getProvidedMarshallerFactory(args[0]);
        MarshallingConfiguration configuration = new MarshallingConfiguration();
        configuration.setVersion(Integer.parseInt(args[1]));
        byte[] input = System.in.readAllBytes();
        if ("write".equals(args[2])) {
            Marshaller marshaller = factory.createMarshaller(configuration);
            marshaller.start(Marshalling.createByteOutput(System.out));
            marshaller.writeObject(new String(input, StandardCharsets.UTF_8));
            marshaller.finish();
            marshaller.close();
        } else {
            Unmarshaller unmarshaller = factory.createUnmarshaller(configuration);
            unmarshaller.start(Marshalling.createByteInput(new ByteArrayInputStream(input)));
            String value = (String) unmarshaller.readObject();
            System.out.println(Base64.getEncoder().encodeToString(value.getBytes(StandardCharsets.UTF_8)));
            System.out.println(unmarshaller.read());
            unmarshaller.finish();
            unmarshaller.close();
        }
    }
}
