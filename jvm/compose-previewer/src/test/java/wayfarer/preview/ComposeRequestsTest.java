package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;

import java.io.StringReader;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import org.junit.jupiter.api.Test;

/** The requests as the app writes them (the golden example shared with its tests) and as the previewer takes them. */
class ComposeRequestsTest {
    @Test
    void theGoldenRequestReads() throws Exception {
        String line = Files.readString(Path.of(System.getProperty("wayfarer.composePreviewProtocol"), "request.json")).trim();
        ComposeRequests.Request request = ComposeRequests.request(line);
        assertEquals(new ComposeRequests.Request(7, 3, "/work/app/src/main/kotlin/app/Previews.kt", "app.PreviewsKt", "RowsDark",
            360, 0, 0xFFFFFFFFL, 1.5), request);
        assertEquals(0xFFFFFFFF, request.background().intValue(), "ARGB, white");
    }

    @Test
    void aRequestNeedsItsClassAndFunction() {
        assertThrows(IllegalArgumentException.class, () -> ComposeRequests.request("{\"sequence\":1,\"className\":\"a.BKt\"}"));
        assertThrows(IllegalArgumentException.class, () -> ComposeRequests.request("[1]"));
        ComposeRequests.Request alone = ComposeRequests.request("{\"sequence\":4,\"className\":\"a.BKt\",\"function\":\"P\",\"widthDp\":-3}");
        assertEquals(4, alone.batch(), "without a batch, its own");
        assertEquals(0, alone.widthDp(), "a side that is not positive is the content's own");
        assertNull(alone.background());
        assertEquals(1, alone.scale());
    }

    @Test
    void aNewerBatchDropsWhatIsLeftOfAnOlderOne() throws Exception {
        ComposeRequests requests = new ComposeRequests();
        String lines = String.join("\n",
            line(1, 1, "A"), line(2, 1, "B"), line(3, 2, "C"), line(4, 1, "late"), line(5, 2, "D"), "not json", "");
        requests.read(new StringReader(lines));
        List<String> drawn = new ArrayList<>();
        for (ComposeRequests.Request next = requests.next(); next != null; next = requests.next()) {
            drawn.add(next.function());
        }
        assertEquals(List.of("C", "D"), drawn);
    }

    private static String line(int sequence, int batch, String function) {
        return "{\"sequence\":" + sequence + ",\"batch\":" + batch + ",\"className\":\"a.BKt\",\"function\":\"" + function + "\"}";
    }
}
