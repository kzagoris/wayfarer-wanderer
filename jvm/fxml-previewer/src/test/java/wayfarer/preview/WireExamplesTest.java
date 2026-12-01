package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.io.StringWriter;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Base64;
import java.util.List;
import org.junit.jupiter.api.Test;

/** The golden examples the C# tests read too: the previewer writes each reply as its line, and reads the request. */
class WireExamplesTest {
    private static final Path EXAMPLES = Path.of(System.getProperty("wayfarer.previewProtocol"));
    static final String PNG = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGPUqu/5f0JrfSMAEpsEWJ0RTRsAAAAASUVORK5CYII=";

    @Test
    void aFrameIsWrittenAsTheExampleSays() throws IOException {
        Wire.Reply frame = Wire.Reply.frame(7, Base64.getDecoder().decode(PNG), 1.5,
                List.of(new Wire.Box(12, 2, 0, 0, 320, 180.5), new Wire.Box(18, 10, 16, 16, 148.25, 25)),
                List.of(new Wire.Note("Scripts are not run in the preview.", 3)));
        assertEquals(example("reply-frame.json"), Wire.line(frame));
    }

    @Test
    void anErrorAndNothingAreWrittenAsTheExamplesSay() throws IOException {
        Wire.Reply error = Wire.Reply.error(8, 1, "The element type \"VBox\" must be terminated by the matching end-tag \"</VBox>\".", 4, 3);
        assertEquals(example("reply-error.json"), Wire.line(error));
        Wire.Reply nothing = Wire.Reply.nothing(9, 2, "The design is too large to draw: 9000 × 10");
        assertEquals(example("reply-nothing.json"), Wire.line(nothing));
    }

    @Test
    void theRequestReads() throws IOException {
        Wire.Request request = Wire.request(example("request.json"));
        assertEquals(7, request.sequence());
        assertEquals("/work/app/src/main/resources/app/main-view.fxml", request.path());
        assertEquals("<VBox xmlns:fx=\"http://javafx.com/fxml\">\n  <Label text=\"Wayfarer — preview\"/>\n</VBox>\n", request.xaml());
        assertEquals(1.5, request.scale());
        assertEquals(List.of("/work/app/target/classes", "/work/app/src/main/resources"), request.resourceRoots());
    }

    @Test
    void requestsReadAsSystemTextJsonWritesThem() {
        // Escaped as its default encoder escapes, names in any case, scale left out, the application's file as an object.
        Wire.Request request = Wire.request("{\"Sequence\":3,\"Path\":\"a.fxml\",\"Xaml\":\"\\u003CVBox/\\u003E \\u2014\",\"application\":{\"path\":\"x\"}}");
        assertEquals(3, request.sequence());
        assertEquals("<VBox/> —", request.xaml());
        assertEquals(1, request.scale());
        assertEquals(List.of(), request.resourceRoots());
        assertEquals(0, request.width());
        assertEquals(0, request.height());
        Wire.Request sized = Wire.request("{\"sequence\":4,\"xaml\":\"<VBox/>\",\"width\":380,\"height\":-2}");
        assertEquals(380, sized.width());
        assertEquals(0, sized.height());
        assertThrows(IllegalArgumentException.class, () -> Wire.request("{\"sequence\":1}"));
        assertThrows(IllegalArgumentException.class, () -> Wire.request("[1,2]"));
        assertThrows(IllegalArgumentException.class, () -> Wire.request("{\"sequence\":1,"));
    }

    @Test
    void anAnswerIsOneWholeLine() throws IOException {
        StringWriter out = new StringWriter();
        Wire.answer(out, Wire.Reply.error(1, 1, "line one\nline two\u2028", null, null));
        String written = out.toString();
        assertTrue(written.endsWith("\n"));
        assertEquals(1, written.strip().lines().count());
        assertEquals("{\"kind\":\"error\",\"sequence\":1,\"scale\":1,\"message\":\"line one\\nline two\\u2028\"}\n", written);
    }

    private static String example(String file) throws IOException {
        return Files.readString(EXAMPLES.resolve(file), StandardCharsets.UTF_8).strip();
    }
}
