package wayfarer.host;

import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.function.Supplier;

/** Whether a request was cancelled, with what to tell when it is: the thread running it and any build tool's own token. */
public final class Cancellation {
    private final List<Runnable> listeners = new CopyOnWriteArrayList<>();
    private volatile boolean cancelled;
    private volatile Thread thread;
    /** Whether the thread waits for a build tool that hears of the cancel itself. Read and changed with this held. */
    private boolean outwaits;

    public boolean isCancelled() {
        return cancelled;
    }

    public void throwIfCancelled() {
        if (cancelled) {
            throw new Cancelled();
        }
    }

    /** Runs {@code listener} on cancel, at once when the request is cancelled already. */
    public void onCancel(Runnable listener) {
        listeners.add(listener);
        if (cancelled) {
            listener.run();
        }
    }

    public void cancel() {
        if (cancelled) {
            return;
        }
        cancelled = true;
        listeners.forEach(Runnable::run);
        synchronized (this) {
            Thread running = thread;
            if (running != null && !outwaits) {
                running.interrupt();
            }
        }
    }

    /**
     * Runs a build that is told of a cancel by its own token, and waits until it has ended: an interrupt would end the wait at once,
     * and the request would be answered while the build goes on. Not begun where the request is cancelled already.
     */
    public <T> T outwait(Supplier<T> build) {
        synchronized (this) {
            throwIfCancelled();
            outwaits = true;
        }
        try {
            return build.get();
        } finally {
            synchronized (this) {
                outwaits = false;
            }
        }
    }

    void bind(Thread running) {
        thread = running;
        if (cancelled) {
            running.interrupt();
        }
    }

    void unbind() {
        thread = null;
    }

    public static final class Cancelled extends RuntimeException {
        private static final long serialVersionUID = 1L;

        public Cancelled() {
            super("cancelled", null, false, false);
        }
    }
}
