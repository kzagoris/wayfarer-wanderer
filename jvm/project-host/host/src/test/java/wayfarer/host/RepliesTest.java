package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.Reader;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.concurrent.TimeUnit;
import org.junit.jupiter.api.Test;

class RepliesTest {
    /** Whole across the pieces it is held in, a letter of several bytes on their edges among them. */
    @Test
    void anAnswerIsWrittenAsItIs() {
        for (int length : new int[] {0, 1, 8 * 1024 - 20, 100_000, 3_000_000}) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            String text = "é€😀".repeat(length / 4) + "\n\"";
            new Replies(out).partial(7, text);
            String line = out.toString(StandardCharsets.UTF_8);
            assertEquals(line.length() - 1, line.indexOf('\n'));
            JsonObject read = JsonParser.parseString(line).getAsJsonObject();
            assertEquals(7, read.get("id").getAsInt());
            assertEquals(text, read.get("partial").getAsString());
        }
    }

    /** The limit is of bytes, the line's end among them; nothing of a longer one is sent. */
    @Test
    void anAnswerOverTheLimitIsNotSent() {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        String text = "x".repeat(50_000);
        int whole = "{\"id\":7,\"result\":\"\"}\n".length() + text.length();
        new Replies(out, whole).result(7, text);
        assertEquals(whole, out.size());
        Problems.Problem tooLong = assertThrows(Problems.Problem.class, () -> new Replies(out, whole - 1).result(7, text));
        assertEquals("the answer is longer than the " + (whole - 1) + " bytes the app reads", tooLong.getMessage());
        assertThrows(Problems.Problem.class, () -> new Replies(out, whole).result(7, "é" + text));
        assertEquals(whole, out.size());
    }

    /** What asked for it is told, whether it is the whole answer or a part, and the host answers on. */
    @Test
    void theRequestAloneFails() throws Exception {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        Host host = new Host(new Replies(out, 1000), Methods.standard(true));
        List<String> requests = List.of("{\"id\":1,\"method\":\"test.long\",\"params\":{\"count\":5000}}\n",
                "{\"id\":2,\"method\":\"test.long\",\"params\":{\"count\":5000,\"partial\":true}}\n", "{\"id\":3,\"method\":\"test.long\",\"params\":{\"count\":5}}\n");
        host.run(new Reader() {
            private int next;

            // Each once the one before is answered, and the end, which cancels what runs, after the last.
            @Override
            public int read(char[] into, int offset, int length) throws IOException {
                long until = System.nanoTime() + TimeUnit.SECONDS.toNanos(30);
                while (out.toString(StandardCharsets.UTF_8).lines().count() < next) {
                    if (System.nanoTime() > until) {
                        throw new IOException("no answer to request " + next);
                    }
                    Thread.onSpinWait();
                }
                if (next == requests.size()) {
                    return -1;
                }
                String request = requests.get(next++);
                request.getChars(0, request.length(), into, offset);
                return request.length();
            }

            @Override
            public void close() {
            }
        });
        String why = "the answer is longer than the 1000 bytes the app reads";
        assertEquals(List.of("{\"id\":1,\"error\":\"" + why + "\"}", "{\"id\":2,\"error\":\"" + why + "\"}", "{\"id\":3,\"result\":\"xxxxx\"}"),
                out.toString(StandardCharsets.UTF_8).lines().toList());
    }
}
