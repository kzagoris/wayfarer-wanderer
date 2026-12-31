package wayfarer.host;

import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.function.Supplier;

/** Whether a request was cancelled, with what to tell when it is: the thread running it and any build tool's own token. */
public final class Cancellation {
    private final List<Runnable> listeners = new CopyOnWriteArrayList<>();
    private volatile boolean cancelled;
    private volatile Thread thread;
    /** Open once everything was told of the cancel. */
    private final CountDownLatch told = new CountDownLatch(1);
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
        synchronized (this) {
            if (cancelled) {
                return;
            }
            cancelled = true;
        }
        try {
            listeners.forEach(Runnable::run);
            synchronized (this) {
                Thread running = thread;
                if (running != null && !outwaits) {
                    running.interrupt();
                }
            }
        } finally {
            told.countDown();
        }
    }

    /**
     * Waits, where the request is cancelled, until everything was told of it. The app may end the host as soon as it has the answer, and
     * what was not yet killed by then would run on: a killed child's end is seen before its parent is killed too.
     */
    void awaitTold() {
        boolean interrupted = false;
        while (cancelled) {
            try {
                told.await();
                break;
            } catch (InterruptedException again) {
                interrupted = true;
            }
        }
        if (interrupted) {
            Thread.currentThread().interrupt();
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

    synchronized void unbind() {
        thread = null;
    }

    public static final class Cancelled extends RuntimeException {
        private static final long serialVersionUID = 1L;

        public Cancelled() {
            super("cancelled", null, false, false);
        }
    }
}
