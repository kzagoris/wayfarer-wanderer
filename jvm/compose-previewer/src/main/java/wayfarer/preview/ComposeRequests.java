package wayfarer.preview;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.Reader;
import java.util.ArrayDeque;
import java.util.Deque;
import java.util.Map;

/**
 * The Compose previewer's requests, read on a thread of their own until the app closes the previewer's input. A file's
 * previews come as one batch, a request each; a newer batch drops what is left of an older one, so only the file as it
 * was last built is drawn, every preview of it in turn.
 */
final class ComposeRequests {
    /**
     * One {@code @Preview} function to draw (the app's {@code ComposePreviewRequest}): the batch it belongs to, the class
     * holding it (a file's facade, {@code app.WorkspacesKt}), its name, the size to draw at in dp (0 for its content's
     * own), the colour behind it as ARGB (null for none), and the scale the pane's window draws at.
     */
    record Request(int sequence, int batch, String path, String className, String function, double widthDp, double heightDp,
                   Long background, double scale) {
    }

    private final Object gate = new Object();
    private final Deque<Request> waiting = new ArrayDeque<>();
    private int newestBatch = Integer.MIN_VALUE;
    private boolean ended;

    /** A request's line read; an {@link IllegalArgumentException} for one that is not a request. */
    static Request request(String line) {
        if (!(Json.read(line) instanceof Map<?, ?> members)) {
            throw new IllegalArgumentException("A request is a JSON object");
        }
        if (!(member(members, "sequence") instanceof Double sequence)
                || !(member(members, "className") instanceof String className) || className.isBlank()
                || !(member(members, "function") instanceof String function) || function.isBlank()) {
            throw new IllegalArgumentException("A request needs its sequence, className and function");
        }
        int batch = member(members, "batch") instanceof Double number ? number.intValue() : sequence.intValue();
        double scale = member(members, "scale") instanceof Double factor && factor > 0 ? factor : 1;
        Long background = member(members, "background") instanceof Double argb ? argb.longValue() : null;
        return new Request(sequence.intValue(), batch, member(members, "path") instanceof String path ? path : "", className,
            function, side(member(members, "widthDp")), side(member(members, "heightDp")), background, scale);
    }

    /** A side asked for: a positive number of dp no larger than a frame's largest side, else 0 for the content's own. */
    private static double side(Object value) {
        return value instanceof Double dp && dp > 0 && dp <= Wire.LARGEST ? dp : 0;
    }

    /** A member by its name in any case, as System.Text.Json's web defaults read them. */
    private static Object member(Map<?, ?> members, String name) {
        if (members.containsKey(name)) {
            return members.get(name);
        }
        for (Map.Entry<?, ?> member : members.entrySet()) {
            if (member.getKey() instanceof String key && key.equalsIgnoreCase(name)) {
                return member.getValue();
            }
        }
        return null;
    }

    /** Reads requests until the input ends; a line that is not a request is said on standard error and skipped. */
    void read(Reader input) {
        try (BufferedReader lines = new BufferedReader(input)) {
            String line;
            while ((line = lines.readLine()) != null) {
                if (line.isBlank()) {
                    continue;
                }
                try {
                    offer(request(line));
                } catch (IllegalArgumentException error) {
                    System.err.println("A request that does not read: " + error.getMessage());
                }
            }
        } catch (IOException error) {
            System.err.println("The previewer's requests ended: " + error.getMessage());
        }
        synchronized (gate) {
            ended = true;
            gate.notifyAll();
        }
    }

    /** A request read: a newer batch drops what waits of older ones; one of an older batch than the newest is dropped. */
    void offer(Request request) {
        synchronized (gate) {
            if (request.batch() < newestBatch) {
                return;
            }
            if (request.batch() > newestBatch) {
                newestBatch = request.batch();
                waiting.clear();
            }
            waiting.addLast(request);
            gate.notifyAll();
        }
    }

    /** The next request of the newest batch, waited for; null once the requests have ended and none waits. */
    Request next() throws InterruptedException {
        synchronized (gate) {
            while (waiting.isEmpty() && !ended) {
                gate.wait();
            }
            return waiting.pollFirst();
        }
    }
}
