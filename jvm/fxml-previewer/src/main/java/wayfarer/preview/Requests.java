package wayfarer.preview;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.Reader;

/**
 * The previewer's requests, read on a thread of their own until the app closes the previewer's input, the newest waiting
 * for the drawing to take it: one read while another is drawn replaces any still waiting, so only the newest text is
 * drawn (Passenger's {@code PreviewRequests<T>}).
 */
final class Requests {
    private final Object gate = new Object();
    private Wire.Request waiting;
    private boolean ended;

    /** Reads requests until the input ends; a line that is not a request is said on standard error and skipped. */
    void read(Reader input) {
        try (BufferedReader lines = new BufferedReader(input)) {
            String line;
            while ((line = lines.readLine()) != null) {
                if (line.isBlank()) {
                    continue;
                }
                Wire.Request request;
                try {
                    request = Wire.request(line);
                } catch (IllegalArgumentException error) {
                    System.err.println("A request that does not read: " + error.getMessage());
                    continue;
                }
                offer(request);
            }
        } catch (IOException error) {
            System.err.println("The previewer's requests ended: " + error.getMessage());
        }
        synchronized (gate) {
            ended = true;
            gate.notifyAll();
        }
    }

    /** A request read: it replaces any still waiting. */
    void offer(Wire.Request request) {
        synchronized (gate) {
            waiting = request;
            gate.notifyAll();
        }
    }

    /** The newest request not yet drawn, waited for; null once the requests have ended. */
    Wire.Request next() throws InterruptedException {
        synchronized (gate) {
            while (waiting == null && !ended) {
                gate.wait();
            }
            Wire.Request next = waiting;
            waiting = null;
            return next;
        }
    }
}
