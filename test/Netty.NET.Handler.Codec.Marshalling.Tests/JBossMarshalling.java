import java.io.BufferedReader;
import java.io.ByteArrayInputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.Base64;
import org.jboss.marshalling.ByteInput;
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
        if ("decode".equals(args[2])) {
            try (Unmarshaller unmarshaller = factory.createUnmarshaller(configuration)) {
                unmarshaller.start(new ChannelInput());
                System.out.println("started");
                String value = (String) unmarshaller.readObject();
                System.out.println("value " + Base64.getEncoder().encodeToString(value.getBytes(StandardCharsets.UTF_8)));
                unmarshaller.finish();
            }
            System.out.println("finished");
            return;
        }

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

    // Forward JBoss reads to the decoder without pre-reading or framing its input.
    private static final class ChannelInput implements ByteInput {
        private final BufferedReader responses =
                new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII));

        private String request(String command) throws IOException {
            System.out.println(command);
            String response = responses.readLine();
            if (response == null) {
                throw new EOFException();
            }
            return response;
        }

        @Override
        public int available() throws IOException {
            return Integer.parseInt(request("available"));
        }

        @Override
        public int read() throws IOException {
            return Integer.parseInt(request("read"));
        }

        @Override
        public int read(byte[] bytes) throws IOException {
            return read(bytes, 0, bytes.length);
        }

        @Override
        public int read(byte[] bytes, int offset, int length) throws IOException {
            String response = request("bytes " + length);
            if ("-1".equals(response)) {
                return -1;
            }
            byte[] data = Base64.getDecoder().decode(response);
            System.arraycopy(data, 0, bytes, offset, data.length);
            return data.length;
        }

        @Override
        public long skip(long bytes) throws IOException {
            return Long.parseLong(request("skip " + bytes));
        }

        @Override
        public void close() {
        }
    }
}
