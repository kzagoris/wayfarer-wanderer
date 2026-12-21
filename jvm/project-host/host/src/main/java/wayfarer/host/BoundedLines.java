package wayfarer.host;

import java.io.IOException;
import java.io.Reader;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Lines of a stream (\n, \r or \r\n), as BufferedReader has them, of which none holds more memory than its limit: a longer one is
 * told at once by how it starts, and what is left of it is passed over when the next is asked for.
 */
final class BoundedLines {
    /** How much of a line cut short is told. */
    static final int HEAD = 4096;

    /** A line without its end, or how one longer than the limit starts. */
    record Line(String text, boolean cut) {
    }

    private static final Pattern ID = Pattern.compile("^\\s*\\{\\s*\"id\"\\s*:\\s*(\\d{1,9})\\s*[,}]");

    private final Reader in;
    private final int limit;
    private final Runnable check;
    private final char[] chunk = new char[8192];
    private int at;
    private int end;
    private boolean passing;
    private boolean feed;

    BoundedLines(Reader in, int limit) {
        this(in, limit, () -> { });
    }

    /** {@code check} is asked as each piece is read, of a line passed over too, and ends the reading by what it throws. */
    BoundedLines(Reader in, int limit, Runnable check) {
        this.in = in;
        this.limit = limit;
        this.check = check;
    }

    /** The next line; null at the end of the stream. */
    Line next() throws IOException {
        StringBuilder line = null;
        while (true) {
            if (at == end) {
                check.run();
                end = in.read(chunk, 0, chunk.length);
                at = 0;
                if (end <= 0) {
                    end = 0;
                    return line == null ? null : new Line(line.toString(), false);
                }
            }
            if (feed) {
                feed = false;
                if (chunk[at] == '\n') {
                    at++;
                    continue;
                }
            }
            int start = at;
            while (at < end && chunk[at] != '\n' && chunk[at] != '\r') {
                at++;
            }
            boolean ended = at < end;
            if (!passing) {
                line = line == null ? new StringBuilder() : line;
                int room = limit - line.length();
                line.append(chunk, start, Math.min(room, at - start));
                passing = at - start > room;
            }
            boolean cut = passing;
            if (ended) {
                feed = chunk[at++] == '\r';
                passing = false;
            }
            if (cut && line != null) {
                return new Line(line.substring(0, Math.min(HEAD, line.length())), true);
            }
            if (ended && line != null) {
                return new Line(line.toString(), false);
            }
        }
    }

    /** The id a request starts with, however much of it is there; null where it starts with none. */
    static Integer idOf(String head) {
        Matcher id = ID.matcher(head);
        return id.find() ? Integer.valueOf(id.group(1)) : null;
    }
}
