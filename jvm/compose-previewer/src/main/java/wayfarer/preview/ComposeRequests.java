package wayfarer.preview;

import java.io.Reader;
import java.util.Map;

/**
 * The Compose previewer's requests, read on a thread of their own until the app closes the previewer's input. A file's
 * previews come as one batch, a request each; a newer batch drops what is left of an older one, so only the file as it
 * was last built is drawn, every preview of it in turn ({@link Requests.Batches}).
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

    private final Requests<Request> requests = new Requests<>(ComposeRequests::request, new Requests.Batches<>(Request::batch));

    /** A request's line read; an {@link IllegalArgumentException} for one that is not a request. */
    static Request request(String line) {
        if (!(Json.read(line) instanceof Map<?, ?> members)) {
            throw new IllegalArgumentException("A request is a JSON object");
        }
        if (!(Wire.member(members, "sequence") instanceof Double sequence)
                || !(Wire.member(members, "className") instanceof String className) || className.isBlank()
                || !(Wire.member(members, "function") instanceof String function) || function.isBlank()) {
            throw new IllegalArgumentException("A request needs its sequence, className and function");
        }
        int batch = Wire.member(members, "batch") instanceof Double number ? number.intValue() : sequence.intValue();
        double scale = Wire.member(members, "scale") instanceof Double factor && factor > 0 ? factor : 1;
        Long background = Wire.member(members, "background") instanceof Double argb ? argb.longValue() : null;
        return new Request(sequence.intValue(), batch, Wire.member(members, "path") instanceof String path ? path : "", className,
            function, side(Wire.member(members, "widthDp")), side(Wire.member(members, "heightDp")), background, scale);
    }

    /** A side asked for: a positive number of dp no larger than a frame's largest side, else 0 for the content's own. */
    private static double side(Object value) {
        return value instanceof Double dp && dp > 0 && dp <= Wire.LARGEST ? dp : 0;
    }

    /** The shared queue: every request of the newest batch, in order. */
    Requests<Request> requests() {
        return requests;
    }

    /** Reads requests until the input ends; a line that is not a request is said on standard error and skipped. */
    void read(Reader input) {
        requests.read(input);
    }

    /** The next request of the newest batch, waited for; null once the requests have ended and none waits. */
    Request next() throws InterruptedException {
        return requests.next();
    }
}
