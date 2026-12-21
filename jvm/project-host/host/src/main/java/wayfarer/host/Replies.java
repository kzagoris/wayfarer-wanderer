package wayfarer.host;

import com.google.gson.JsonIOException;
import com.google.gson.JsonObject;
import java.io.IOException;
import java.io.OutputStream;
import java.io.OutputStreamWriter;
import java.io.UncheckedIOException;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/**
 * Replies written to the protocol's stream, each line whole under one lock. A line is made of its value as bytes at once, held
 * until it is known to be whole; one longer than the app reads is not sent, and fails what asked for it.
 */
public final class Replies {
    private final OutputStream out;
    private final int longest;

    public Replies(OutputStream out) {
        this(out, Protocol.LONGEST_ANSWER);
    }

    Replies(OutputStream out, int longest) {
        this.out = out;
        this.longest = longest;
    }

    public void partial(int id, Object value) {
        write(id, "partial", value);
    }

    public void result(int id, Object value) {
        write(id, "result", value);
    }

    public void error(int id, String reason) {
        error(id, reason, null);
    }

    public void error(int id, String reason, Protocol.Failure failure) {
        JsonObject line = new JsonObject();
        line.addProperty("id", id);
        line.addProperty("error", reason == null ? "failed" : reason);
        if (failure != null) {
            line.add("failure", Host.JSON.toJsonTree(failure));
        }
        send(line, "", "");
    }

    private void write(int id, String kind, Object value) {
        send(value, "{\"id\":" + id + ",\"" + kind + "\":", "}");
    }

    private void send(Object value, String before, String after) {
        Held held = new Held(longest);
        try (Writer writer = new OutputStreamWriter(held, StandardCharsets.UTF_8)) {
            writer.write(before);
            Host.JSON.toJson(value, writer);
            writer.write(after);
            writer.write('\n');
        } catch (IOException | JsonIOException tooLong) {
            throw new Problems.Problem("the answer is longer than the " + longest + " bytes the app reads");
        }
        synchronized (this) {
            try {
                held.writeTo(out);
                out.flush();
            } catch (IOException error) {
                // The app has gone, and nothing reads what is left.
                throw new UncheckedIOException(error);
            }
        }
    }

    /** The bytes of a line, in pieces so that none is copied as they grow, and no more than a limit of them. */
    private static final class Held extends OutputStream {
        private final List<byte[]> pieces = new ArrayList<>();
        private final int most;
        private int whole;
        private byte[] piece = new byte[8 * 1024];
        private int used;

        Held(int most) {
            this.most = most;
        }

        @Override
        public void write(int b) throws IOException {
            write(new byte[] {(byte) b}, 0, 1);
        }

        @Override
        public void write(byte[] bytes, int offset, int length) throws IOException {
            if (length > most - whole - used) {
                throw new IOException("too long");
            }
            int from = offset;
            int left = length;
            while (left > 0) {
                if (used == piece.length) {
                    pieces.add(piece);
                    whole += used;
                    piece = new byte[Math.min(piece.length * 2, 1024 * 1024)];
                    used = 0;
                }
                int some = Math.min(left, piece.length - used);
                System.arraycopy(bytes, from, piece, used, some);
                used += some;
                from += some;
                left -= some;
            }
        }

        void writeTo(OutputStream out) throws IOException {
            for (byte[] each : pieces) {
                out.write(each);
            }
            out.write(piece, 0, used);
        }
    }
}
