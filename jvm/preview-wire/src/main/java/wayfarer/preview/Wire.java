package wayfarer.preview;

import java.io.IOException;
import java.io.Writer;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;

/**
 * The preview wire as the previewer speaks it: Passenger's {@code PreviewWire} (vendor/passenger/src/Passenger.Core/
 * PreviewWire.cs), one JSON object a line each way, in System.Text.Json's web names (camelCase, nulls left out). The
 * request is the app's {@code FxmlPreviewRequest}; the golden examples under jvm/fxml-previewer/protocol are read by
 * the tests of both ends.
 */
final class Wire {
    static final String FRAME = "frame";
    static final String ERROR = "error";
    static final String NOTHING = "nothing";

    /** The largest side a frame is drawn at, in pixels (PreviewWire.Largest). */
    static final int LARGEST = 8192;

    private Wire() {
    }

    /**
     * A file to draw: its path and text as they stand, the scale its pane's window draws at, the folders its
     * project's resources are found in besides the classpath (a module's resource roots, its build output's first), and
     * the size to lay the design out at, in its units, each side 0 where the root's own size stands.
     */
    record Request(int sequence, String path, String xaml, double scale, List<String> resourceRoots, double width, double height) {

        Request(int sequence, String path, String xaml, double scale, List<String> resourceRoots) {
            this(sequence, path, xaml, scale, resourceRoots, 0, 0);
        }
    }

    /**
     * An element's start tag (line and column from 1, at its name) and its box in the design's units; for a grid
     * container, also its rows' and columns' cells (each from its start to its end, gaps between them left out), in the
     * same units, null for any other element.
     */
    record Box(int line, int column, double x, double y, double width, double height, List<Band> rows, List<Band> columns) {

        Box(int line, int column, double x, double y, double width, double height) {
            this(line, column, x, y, width, height, null, null);
        }
    }

    /** A grid row's (top to bottom) or column's (left to right) stretch in the design's units, and the weight its
     *  layout gave it where the layout has weights (GridBagLayout's {@code getLayoutWeights}), else null. */
    record Band(double start, double end, Double weight) {

        Band(double start, double end) {
            this(start, end, null);
        }
    }

    /** Something the frame was drawn without, with the line of the element it is about where it has one. */
    record Note(String message, Integer line) {
    }

    /** The answer to the newest request read (PreviewReply). */
    record Reply(String kind, int sequence, byte[] png, double scale, List<Box> elements, String message,
                 Integer line, Integer column, List<Note> notes) {

        static Reply frame(int sequence, byte[] png, double scale, List<Box> elements, List<Note> notes) {
            return new Reply(FRAME, sequence, png, scale, elements, null, null, null, notes.isEmpty() ? null : notes);
        }

        static Reply error(int sequence, double scale, String message, Integer line, Integer column) {
            return new Reply(ERROR, sequence, null, scale, null, message, line, column, null);
        }

        static Reply nothing(int sequence, double scale, String message) {
            return new Reply(NOTHING, sequence, null, scale, null, message, null, null, null);
        }
    }

    /** A request's line read; an {@link IllegalArgumentException} for one that is not a request. */
    static Request request(String line) {
        if (!(Json.read(line) instanceof Map<?, ?> members)) {
            throw new IllegalArgumentException("A request is a JSON object");
        }
        Object sequence = member(members, "sequence");
        Object path = member(members, "path");
        Object xaml = member(members, "xaml");
        Object scale = member(members, "scale");
        Object roots = member(members, "resourceRoots");
        Object wide = member(members, "width");
        Object high = member(members, "height");
        if (!(sequence instanceof Double number) || !(xaml instanceof String text)) {
            throw new IllegalArgumentException("A request needs its sequence and its xaml");
        }
        List<String> resourceRoots = new ArrayList<>();
        if (roots instanceof List<?> list) {
            for (Object root : list) {
                if (root instanceof String folder) {
                    resourceRoots.add(folder);
                }
            }
        }
        double drawnAt = scale instanceof Double factor && factor > 0 ? factor : 1;
        return new Request(number.intValue(), path instanceof String file ? file : "", text, drawnAt, List.copyOf(resourceRoots),
            side(wide), side(high));
    }

    /** A design side asked for: a finite positive number of the design's units, else 0 for the root's own. */
    private static double side(Object value) {
        return value instanceof Double units && Double.isFinite(units) && units > 0 ? units : 0;
    }

    /** A member by its name in any case, as System.Text.Json's web defaults read them. */
    static Object member(Map<?, ?> members, String name) {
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

    /** A reply as its line, without the line's end, its members in PreviewReply's order. */
    static String line(Reply reply) {
        StringBuilder out = new StringBuilder(reply.png() == null ? 128 : reply.png().length * 4 / 3 + 256);
        out.append("{\"kind\":");
        Json.string(out, reply.kind());
        out.append(",\"sequence\":").append(reply.sequence());
        if (reply.png() != null) {
            out.append(",\"png\":\"").append(Base64.getEncoder().encodeToString(reply.png())).append('"');
        }
        out.append(",\"scale\":");
        Json.number(out, reply.scale());
        if (reply.elements() != null) {
            out.append(",\"elements\":[");
            for (int i = 0; i < reply.elements().size(); i++) {
                Box box = reply.elements().get(i);
                out.append(i == 0 ? "" : ",").append("{\"line\":").append(box.line()).append(",\"column\":").append(box.column());
                out.append(",\"x\":");
                Json.number(out, box.x());
                out.append(",\"y\":");
                Json.number(out, box.y());
                out.append(",\"width\":");
                Json.number(out, box.width());
                out.append(",\"height\":");
                Json.number(out, box.height());
                bands(out, "rows", box.rows());
                bands(out, "columns", box.columns());
                out.append('}');
            }
            out.append(']');
        }
        if (reply.message() != null) {
            out.append(",\"message\":");
            Json.string(out, reply.message());
        }
        if (reply.line() != null) {
            out.append(",\"line\":").append(reply.line());
        }
        if (reply.column() != null) {
            out.append(",\"column\":").append(reply.column());
        }
        if (reply.notes() != null) {
            out.append(",\"notes\":[");
            for (int i = 0; i < reply.notes().size(); i++) {
                Note note = reply.notes().get(i);
                out.append(i == 0 ? "" : ",").append("{\"message\":");
                Json.string(out, note.message());
                if (note.line() != null) {
                    out.append(",\"line\":").append(note.line());
                }
                out.append('}');
            }
            out.append(']');
        }
        return out.append('}').toString();
    }

    /** A member listing bands, as {@code ,"rows":[{"start":0,"end":24},…]}; nothing for none. */
    private static void bands(StringBuilder out, String name, List<Band> bands) {
        if (bands == null) {
            return;
        }
        out.append(",\"").append(name).append("\":[");
        for (int i = 0; i < bands.size(); i++) {
            out.append(i == 0 ? "{\"start\":" : ",{\"start\":");
            Json.number(out, bands.get(i).start());
            out.append(",\"end\":");
            Json.number(out, bands.get(i).end());
            if (bands.get(i).weight() != null) {
                out.append(",\"weight\":");
                Json.number(out, bands.get(i).weight());
            }
            out.append('}');
        }
        out.append(']');
    }

    /** A reply written as its line, whole, whichever thread answers. */
    static void answer(Writer protocol, Reply reply) throws IOException {
        String line = line(reply);
        synchronized (protocol) {
            protocol.write(line);
            protocol.write('\n');
            protocol.flush();
        }
    }
}
