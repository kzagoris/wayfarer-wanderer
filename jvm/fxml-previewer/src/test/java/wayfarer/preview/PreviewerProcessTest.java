package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assumptions.assumeTrue;

import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Base64;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.Test;

/**
 * The previewer as the app runs it: its own process, the project's classpath, requests on standard input and replies
 * on standard output. One previewer serves every test that draws, as one serves an editor's pane.
 */
class PreviewerProcessTest {
    private static final Path SAMPLES = Path.of("src", "test", "resources", "samples").toAbsolutePath();
    private static Previewer shared;
    private static int sequence;

    @AfterAll
    static void stop() throws Exception {
        if (shared != null) {
            shared.close();
        }
    }

    @Test
    void theTempConverterDrawsWithEveryElementsBox() throws Exception {
        Path file = SAMPLES.resolve("temp-converter.fxml");
        String text = Files.readString(file);
        Map<?, ?> reply = draw(file, text, 1);
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        assertNull(reply.get("notes"));
        int[] size = pngSize(reply);

        List<Map<?, ?>> elements = elements(reply);
        List<List<Integer>> expected = new ArrayList<>();
        for (String tag : List.of("<VBox", "<HBox", "<TextField", "<ComboBox", "<Button", "<Label")) {
            expected.add(position(text, tag));
        }
        assertEquals(expected, elements.stream().map(PreviewerProcessTest::position).toList(), "every node in pre-order, at its name");

        Map<?, ?> root = elements.get(0);
        assertEquals(0.0, root.get("x"));
        assertEquals(0.0, root.get("y"));
        assertEquals((int) Math.ceil(number(root, "width")), size[0]);
        assertEquals((int) Math.ceil(number(root, "height")), size[1]);
        for (Map<?, ?> element : elements.subList(1, elements.size())) {
            assertTrue(number(element, "x") >= 16 - 0.01 && number(element, "y") >= 16 - 0.01, "inside the padding: " + element);
            assertTrue(number(element, "x") + number(element, "width") <= number(root, "width") + 0.01, "inside the root: " + element);
            assertTrue(number(element, "width") > 0 && number(element, "height") > 0);
        }
        Map<?, ?> field = elements.get(2);
        Map<?, ?> combo = elements.get(3);
        assertEquals(number(field, "x") + number(field, "width") + 8, number(combo, "x"), 0.5, "the HBox's spacing");
        assertTrue(number(elements.get(5), "height") > 45, "the Label is drawn with @temp-converter.css: " + elements.get(5));
    }

    @Test
    void theScaleMultipliesThePixelsNotTheBoxes() throws Exception {
        Path file = SAMPLES.resolve("temp-converter.fxml");
        String text = Files.readString(file);
        Map<?, ?> once = draw(file, text, 1);
        Map<?, ?> twice = draw(file, text, 2);
        assertEquals(2.0, twice.get("scale"));
        assertEquals(elements(once), elements(twice));
        assertEquals((int) Math.ceil(number(elements(twice).get(0), "width") * 2), pngSize(twice)[0]);
        assertEquals((int) Math.ceil(number(elements(twice).get(0), "height") * 2), pngSize(twice)[1]);
    }

    @Test
    void aDesignSizeLaysTheRootOutAtIt() throws Exception {
        Path file = SAMPLES.resolve("temp-converter.fxml");
        String text = Files.readString(file);
        Map<?, ?> sized = draw(file, text, 1, ",\"width\":640,\"height\":480");
        assertEquals("frame", sized.get("kind"), () -> String.valueOf(sized.get("message")));
        assertArrayEquals(new int[] {640, 480}, pngSize(sized));
        Map<?, ?> root = elements(sized).get(0);
        assertEquals(640.0, number(root, "width"), 0.01);
        assertEquals(480.0, number(root, "height"), 0.01);
        Map<?, ?> row = elements(sized).get(1);
        assertEquals(640 - 2 * 16, number(row, "width"), 0.5, "the HBox fills the wider VBox inside its padding: " + row);
    }

    @Test
    void xmlThatIsNotWellFormedSaysWhere() throws Exception {
        Map<?, ?> reply = draw(SAMPLES.resolve("broken.fxml"), "<VBox>\n  <Button text=\"x\">\n</VBox>\n", 1);
        assertEquals("error", reply.get("kind"));
        assertEquals(3.0, reply.get("line"));
        assertNotNull(reply.get("column"));
        assertTrue(String.valueOf(reply.get("message")).contains("Button"), String.valueOf(reply.get("message")));
    }

    @Test
    void aClassThatIsNotThereSaysWhichElement() throws Exception {
        String text = "<?import javafx.scene.layout.VBox?>\n<VBox>\n    <Buttton text=\"x\"/>\n</VBox>\n";
        Map<?, ?> reply = draw(SAMPLES.resolve("unknown.fxml"), text, 1);
        assertEquals("error", reply.get("kind"));
        assertEquals(3.0, reply.get("line"));
        assertEquals(6.0, reply.get("column"));
        assertTrue(String.valueOf(reply.get("message")).contains("Buttton"), String.valueOf(reply.get("message")));
    }

    @Test
    void anIncludedFileIsDrawnWithoutItsControllerOrHandlers() throws Exception {
        Path file = SAMPLES.resolve("with-include.fxml");
        Map<?, ?> reply = draw(file, Files.readString(file), 1);
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        assertEquals(List.of(List.of(3, 2), List.of(4, 6), List.of(5, 6)), elements(reply).stream().map(PreviewerProcessTest::position).toList());
    }

    @Test
    void whatTheProjectWritesToStandardOutputNeverReachesTheProtocol() throws Exception {
        String text = "<?import wayfarer.preview.samples.NoisyLabel?>\n<NoisyLabel text=\"loud\"/>\n";
        Map<?, ?> reply = draw(SAMPLES.resolve("noisy.fxml"), text, 1);
        assertEquals("frame", reply.get("kind"), () -> String.valueOf(reply.get("message")));
        assertEquals(List.of(List.of(2, 2)), elements(reply).stream().map(PreviewerProcessTest::position).toList());
        assertEquals("frame", draw(SAMPLES.resolve("noisy.fxml"), text, 1).get("kind"), "the next reply reads too");
    }

    @Test
    void nothingToDrawSaysWhy() throws Exception {
        Map<?, ?> empty = draw(SAMPLES.resolve("empty.fxml"), "  \n", 1);
        assertEquals("nothing", empty.get("kind"));
        assertFalse(String.valueOf(empty.get("message")).isBlank());

        String value = "<?import java.lang.String?>\n<String fx:value=\"x\" xmlns:fx=\"http://javafx.com/fxml\"/>\n";
        Map<?, ?> notANode = draw(SAMPLES.resolve("value.fxml"), value, 1);
        assertEquals("nothing", notANode.get("kind"), () -> String.valueOf(notANode.get("message")));
        assertTrue(String.valueOf(notANode.get("message")).contains("String"));

        String large = "<?import javafx.scene.layout.Pane?>\n<Pane prefWidth=\"9000\" prefHeight=\"10\"/>\n";
        Map<?, ?> tooLarge = draw(SAMPLES.resolve("large.fxml"), large, 1);
        assertEquals("nothing", tooLarge.get("kind"));
        assertEquals("The design is too large to draw: 9000 × 10", tooLarge.get("message"));

        String pane = "<?import javafx.scene.layout.Pane?>\n<Pane/>\n";
        Map<?, ?> emptyPane = draw(SAMPLES.resolve("pane.fxml"), pane, 1);
        assertEquals("frame", emptyPane.get("kind"));
        assertArrayEquals(new int[] {600, 400}, pngSize(emptyPane), "a root that asks for no size is drawn at the default");
    }

    @Test
    void withoutJavaFxOnTheClasspathEveryRequestSaysSo() throws Exception {
        try (Previewer alone = Previewer.start(System.getProperty("wayfarer.previewerAlone"))) {
            Map<?, ?> reply = alone.draw(1, SAMPLES.resolve("pane.fxml").toString(), "<Pane/>", 1);
            assertEquals("nothing", reply.get("kind"));
            assertTrue(String.valueOf(reply.get("message")).contains("JavaFX is not on the project's runtime classpath"));
        }
    }

    private static Map<?, ?> draw(Path file, String text, double scale) throws Exception {
        return draw(file, text, scale, "");
    }

    private static Map<?, ?> draw(Path file, String text, double scale, String members) throws Exception {
        if (shared == null) {
            boolean linux = System.getProperty("os.name").toLowerCase(Locale.ROOT).contains("linux");
            assumeTrue(!linux || System.getenv("DISPLAY") != null || System.getenv("WAYLAND_DISPLAY") != null,
                    "JavaFX needs a display on Linux: run the tests under xvfb-run");
            shared = Previewer.start(System.getProperty("wayfarer.previewerClasspath"));
        }
        return shared.draw(++sequence, file.toString(), text, scale, members);
    }

    private static List<Map<?, ?>> elements(Map<?, ?> reply) {
        List<Map<?, ?>> elements = new ArrayList<>();
        for (Object element : (List<?>) reply.get("elements")) {
            elements.add((Map<?, ?>) element);
        }
        return elements;
    }

    private static int[] pngSize(Map<?, ?> reply) {
        byte[] png = Base64.getDecoder().decode((String) reply.get("png"));
        assertArrayEquals(new byte[] {(byte) 0x89, 'P', 'N', 'G'}, Arrays.copyOf(png, 4));
        ByteBuffer header = ByteBuffer.wrap(png, 16, 8);
        return new int[] {header.getInt(), header.getInt()};
    }

    private static double number(Map<?, ?> element, String name) {
        return (Double) element.get(name);
    }

    private static List<Integer> position(Map<?, ?> element) {
        return List.of(((Double) element.get("line")).intValue(), ((Double) element.get("column")).intValue());
    }

    /** The line and column (from 1) of a tag's name, where the tag first starts in the text. */
    private static List<Integer> position(String text, String tag) {
        int at = text.indexOf(tag + " ");
        String before = text.substring(0, at);
        int line = (int) before.chars().filter(c -> c == '\n').count() + 1;
        return List.of(line, at - before.lastIndexOf('\n') + 1);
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
            Path errors = Files.createTempFile("fxml-previewer", ".log");
            Process process = new ProcessBuilder(java, "-cp", classpath, "wayfarer.preview.FxmlPreviewMain")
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

        Map<?, ?> draw(int sequence, String path, String xaml, double scale) throws Exception {
            return draw(sequence, path, xaml, scale, "");
        }

        Map<?, ?> draw(int sequence, String path, String xaml, double scale, String members) throws Exception {
            StringBuilder line = new StringBuilder("{\"sequence\":").append(sequence).append(",\"path\":");
            Json.string(line, path);
            line.append(",\"xaml\":");
            Json.string(line, xaml);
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
