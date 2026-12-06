package wayfarer.preview;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.Reader;
import java.util.ArrayDeque;
import java.util.Deque;
import java.util.function.Function;
import java.util.function.ToIntFunction;

/**
 * A previewer's requests, read on a thread of their own until the app closes the previewer's input, and taken by the
 * drawing: one line is parsed into a request, and a {@link Policy} decides which waiting requests are still worth
 * drawing when a newer one comes (the newest text alone, or every preview of the newest batch).
 */
final class Requests<T> {
    private final Function<String, T> parse;
    private final Policy<T> policy;
    private final Object gate = new Object();
    private final Deque<T> waiting = new ArrayDeque<>();
    private boolean ended;

    Requests(Function<String, T> parse, Policy<T> policy) {
        this.parse = parse;
        this.policy = policy;
    }

    /** What waits to be drawn: which requests a newer one drops, and which is drawn next. */
    interface Policy<T> {
        /** A request read: it is added to those waiting, or drops them (under the gate). */
        void offer(Deque<T> waiting, T request);

        /** The next request to draw, or null where none waits (under the gate). */
        T take(Deque<T> waiting);
    }

    /** Only the newest request waits: one read while another is drawn replaces any still waiting. */
    static final class Latest<T> implements Policy<T> {
        @Override
        public void offer(Deque<T> waiting, T request) {
            waiting.clear();
            waiting.addLast(request);
        }

        @Override
        public T take(Deque<T> waiting) {
            return waiting.pollFirst();
        }
    }

    /**
     * Every request of the newest batch waits, in order: a newer batch drops what is left of an older one, and one of an
     * older batch than the newest is dropped.
     */
    static final class Batches<T> implements Policy<T> {
        private final ToIntFunction<T> batchOf;
        private int newestBatch = Integer.MIN_VALUE;

        Batches(ToIntFunction<T> batchOf) {
            this.batchOf = batchOf;
        }

        @Override
        public void offer(Deque<T> waiting, T request) {
            int batch = batchOf.applyAsInt(request);
            if (batch < newestBatch) {
                return;
            }
            if (batch > newestBatch) {
                newestBatch = batch;
                waiting.clear();
            }
            waiting.addLast(request);
        }

        @Override
        public T take(Deque<T> waiting) {
            return waiting.pollFirst();
        }
    }

    /** Reads requests until the input ends; a line that is not a request is said on standard error and skipped. */
    void read(Reader input) {
        try (BufferedReader lines = new BufferedReader(input)) {
            String line;
            while ((line = lines.readLine()) != null) {
                if (line.isBlank()) {
                    continue;
                }
                T request;
                try {
                    request = parse.apply(line);
                } catch (IllegalArgumentException error) {
                    System.err.println("A request that does not read: " + error.getMessage());
                    continue;
                }
                synchronized (gate) {
                    policy.offer(waiting, request);
                    gate.notifyAll();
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

    /** A request read without the reader: it is offered as a line would be. */
    void offer(T request) {
        synchronized (gate) {
            policy.offer(waiting, request);
            gate.notifyAll();
        }
    }

    /** The next request to draw, waited for; null once the requests have ended and none waits. */
    T next() throws InterruptedException {
        synchronized (gate) {
            while (true) {
                T next = policy.take(waiting);
                if (next != null) {
                    return next;
                }
                if (ended) {
                    return null;
                }
                gate.wait();
            }
        }
    }
}
