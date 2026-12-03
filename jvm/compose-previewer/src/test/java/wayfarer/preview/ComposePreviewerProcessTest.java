package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.awt.image.BufferedImage;
import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Base64;
import java.util.Map;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import javax.imageio.ImageIO;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.Test;

/**
 * The previewer as the app runs it: its own process, a module's classpath (Compose for Desktop and the fixture's
 * previews), requests on standard input and replies on standard output. One previewer serves every test that draws.
 */
class ComposePreviewerProcessTest {
    private static Previewer shared;
    private static int sequence;

    @AfterAll
    static void stop() throws Exception {
        if (shared != null) {
            shared.close();
        }
    }

    @Test
    void aPreviewIsDrawnAtItsContentsSizeTimesTheScale() throws Exception {
        Map<?, ?> reply = draw("RedBox", 2, "");
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        assertEquals(2.0, reply.get("scale"));
        BufferedImage image = image(reply);
        assertEquals(80, image.getWidth());
        assertEquals(40, image.getHeight());
        assertEquals(0xFFFF0000, image.getRGB(40, 20), "red, opaque");
    }

    @Test
    void aPrivatePreviewIsDrawnToo() throws Exception {
        Map<?, ?> reply = draw("PrivateBox", 1, "");
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        assertEquals(0xFF0000FF, image(reply).getRGB(5, 5));
    }

    @Test
    void theSizeAPreviewNamesIsKeptAndItsBackgroundDrawnBehind() throws Exception {
        Map<?, ?> reply = draw("RedBox", 1, ",\"widthDp\":100,\"heightDp\":50,\"background\":" + 0xFFFFFFFFL);
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        BufferedImage image = image(reply);
        assertEquals(100, image.getWidth());
        assertEquals(50, image.getHeight());
        assertEquals(0xFFFF0000, image.getRGB(10, 10), "the box, at the top left");
        assertEquals(0xFFFFFFFF, image.getRGB(90, 40), "the background around it");
    }

    @Test
    void withoutABackgroundWhatIsNotDrawnIsClear() throws Exception {
        Map<?, ?> reply = draw("Clear", 1, "");
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        BufferedImage image = image(reply);
        assertEquals(30, image.getWidth());
        assertEquals(0, image.getRGB(15, 15) >>> 24, "transparent");
    }

    @Test
    void whatAPreviewThrowsIsItsError() throws Exception {
        Map<?, ?> reply = draw("Broken", 1, "");
        assertEquals("error", reply.get("kind"));
        assertEquals("Broken threw IllegalStateException: No workspaces to show", reply.get("message"));
        assertEquals("frame", draw("RedBox", 1, "").get("kind"), "the previewer draws on after a preview fails");
    }

    @Test
    void aPreviewWithParametersOrMissingSaysWhy() throws Exception {
        Map<?, ?> named = draw("Named", 1, "");
        assertEquals("error", named.get("kind"));
        assertTrue(String.valueOf(named.get("message")).contains("only previews without parameters are drawn"), named::toString);
        Map<?, ?> missing = draw("Gone", 1, "");
        assertTrue(String.valueOf(missing.get("message")).startsWith("Gone is not in fixture.PreviewsKt"), missing::toString);
        Map<?, ?> unbuilt = shared.draw(++sequence, "fixture.NotBuiltKt", "P", 1, "");
        assertEquals("error", unbuilt.get("kind"));
        assertTrue(String.valueOf(unbuilt.get("message")).startsWith("fixture.NotBuiltKt is not among the module's built classes"), unbuilt::toString);
    }

    @Test
    void withoutComposeOnTheClasspathEveryRequestSaysSo() throws Exception {
        try (Previewer alone = Previewer.start(System.getProperty("wayfarer.previewerAlone"))) {
            Map<?, ?> reply = alone.draw(1, "fixture.PreviewsKt", "RedBox", 1, "");
            assertEquals("nothing", reply.get("kind"));
            assertTrue(String.valueOf(reply.get("message")).contains("Compose for Desktop is not on the module's runtime classpath"));
        }
    }

    private static Map<?, ?> draw(String function, double scale, String members) throws Exception {
        if (shared == null) {
            shared = Previewer.start(System.getProperty("wayfarer.previewerClasspath"));
        }
        return shared.draw(++sequence, "fixture.PreviewsKt", function, scale, members);
    }

    private static BufferedImage image(Map<?, ?> reply) throws IOException {
        return ImageIO.read(new ByteArrayInputStream(Base64.getDecoder().decode((String) reply.get("png"))));
    }

    /** A previewer process, its replies read as they come. */
    private static final class Previewer implements AutoCloseable {
        private final Process process;
        private final BufferedWriter requests;
        private final BlockingQueue<String> replies = new LinkedBlockingQueue<>();
        private final Path errors;

        private Previewer(Process process, Path errors) {
            this.process = process;
            this.errors = errors;
            this.requests = new BufferedWriter(new OutputStreamWriter(process.getOutputStream(), StandardCharsets.UTF_8));
        }

        static Previewer start(String classpath) throws IOException {
            String java = Path.of(System.getProperty("java.home"), "bin", "java").toString();
            Path errors = Files.createTempFile("compose-previewer", ".log");
            Process process = new ProcessBuilder(java, "-cp", classpath, "wayfarer.preview.ComposePreviewMain")
                    .redirectError(errors.toFile())
                    .start();
            Previewer previewer = new Previewer(process, errors);
            Thread reader = new Thread(() -> {
                try (BufferedReader lines = new BufferedReader(new InputStreamReader(process.getInputStream(), StandardCharsets.UTF_8))) {
                    for (String line = lines.readLine(); line != null; line = lines.readLine()) {
                        previewer.replies.add(line);
                    }
                } catch (IOException ignored) {
                    // The process ended.
                }
            }, "previewer replies");
            reader.setDaemon(true);
            reader.start();
            return previewer;
        }

        Map<?, ?> draw(int sequence, String className, String function, double scale, String members) throws Exception {
            StringBuilder line = new StringBuilder("{\"sequence\":").append(sequence).append(",\"batch\":").append(sequence)
                    .append(",\"path\":\"/work/Previews.kt\",\"xaml\":\"\",\"className\":");
            Json.string(line, className);
            line.append(",\"function\":");
            Json.string(line, function);
            line.append(",\"scale\":");
            Json.number(line, scale);
            requests.write(line.append(members).append("}\n").toString());
            requests.flush();
            while (true) {
                String reply = replies.poll(60, TimeUnit.SECONDS);
                assertNotNull(reply, () -> "no reply within 60 seconds; standard error:\n" + errors());
                // Every line on standard output is the protocol's: one that is not JSON fails here.
                Map<?, ?> read = (Map<?, ?>) Json.read(reply);
                if (((Double) read.get("sequence")).intValue() == sequence) {
                    return read;
                }
            }
        }

        private String errors() {
            try {
                return Files.readString(errors);
            } catch (IOException error) {
                return error.toString();
            }
        }

        @Override
        public void close() throws IOException {
            requests.close();
            boolean ended;
            try {
                ended = process.waitFor(30, TimeUnit.SECONDS);
            } catch (InterruptedException error) {
                Thread.currentThread().interrupt();
                ended = false;
            }
            if (!ended) {
                process.destroyForcibly();
                throw new AssertionError("the previewer did not end with its input; standard error:\n" + errors());
            }
            assertEquals(0, process.exitValue(), () -> "the previewer ends with its input; standard error:\n" + errors());
            Files.deleteIfExists(errors);
        }
    }
}
