package wayfarer.host;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.EnumSet;
import java.util.function.Consumer;
import java.util.function.LongSupplier;
import org.gradle.tooling.LongRunningOperation;
import org.gradle.tooling.events.FinishEvent;
import org.gradle.tooling.events.OperationType;
import org.gradle.tooling.events.ProgressEvent;
import org.gradle.tooling.events.StartEvent;
import org.gradle.tooling.events.StatusEvent;
import org.gradle.tooling.events.download.FileDownloadOperationDescriptor;
import wayfarer.gradle.Redaction;

/**
 * What an import tells the app while it runs, so a slow one is never silent: each line the build prints
 * ({@link Protocol.OutputLine}) and what it is doing now ({@link Protocol.StepTaken}), a download with its bytes. Steps
 * come at most every {@link #STEP_INTERVAL_MS} ms, the latest standing; a download's start and end always go.
 */
final class ImportReports {
    static final long STEP_INTERVAL_MS = 200;

    private final Consumer<Object> partial;
    private final LongSupplier clock;
    private final Object gate = new Object();
    private long lastStep = Long.MIN_VALUE;
    private String lastText;
    private URI downloading;

    ImportReports(Host.Context context) {
        this(context::partial, System::currentTimeMillis);
    }

    ImportReports(Consumer<Object> partial, LongSupplier clock) {
        this.partial = partial;
        this.clock = clock;
    }

    /** Says a step in the host's own words, at once. */
    void step(String text) {
        send(new Protocol.ImportStep(text, null, null), true);
    }

    /** Where the build's standard output and error go: on to the host's standard error, and line by line to the app. */
    OutputStream output() {
        return new Lines(System.err, line -> partial.accept(new Protocol.OutputLine(line)));
    }

    /** Listens to an operation's progress: the classic status descriptions, and file downloads with their bytes. */
    void listenTo(LongRunningOperation operation) {
        operation.addProgressListener((org.gradle.tooling.ProgressListener) event -> status(event.getDescription()));
        operation.addProgressListener((org.gradle.tooling.events.ProgressListener) this::download, EnumSet.of(OperationType.FILE_DOWNLOAD));
    }

    /**
     * The classic description ("Configure project :core"), unless a download speaks for itself; empty says nothing. It may name an
     * address with its password, which goes no further ({@link Redaction}).
     */
    void status(String description) {
        synchronized (gate) {
            if (downloading != null || description == null || description.isBlank()) {
                return;
            }
        }
        send(new Protocol.ImportStep(Redaction.of(description.strip()), null, null), false);
    }

    void download(ProgressEvent event) {
        if (!(event.getDescriptor() instanceof FileDownloadOperationDescriptor descriptor)) {
            return;
        }
        URI uri = descriptor.getUri();
        String text = "Downloading " + fileOf(uri);
        if (event instanceof StartEvent) {
            synchronized (gate) {
                downloading = uri;
            }
            send(new Protocol.ImportStep(text, 0L, null), true);
        } else if (event instanceof StatusEvent status) {
            long total = status.getTotal();
            send(new Protocol.ImportStep(text, status.getProgress(), total > 0 ? total : null), false);
        } else if (event instanceof FinishEvent) {
            synchronized (gate) {
                if (uri.equals(downloading)) {
                    downloading = null;
                }
            }
            send(new Protocol.ImportStep("Downloaded " + fileOf(uri), null, null), true);
        }
    }

    private void send(Protocol.ImportStep step, boolean always) {
        synchronized (gate) {
            long now = clock.getAsLong();
            boolean due = lastStep == Long.MIN_VALUE || now - lastStep >= STEP_INTERVAL_MS;
            if (!always && (!due || step.text().equals(lastText) && step.done() == null)) {
                return;
            }
            lastStep = now;
            lastText = step.text();
        }
        partial.accept(new Protocol.StepTaken(step));
    }

    /**
     * Splits what is written into lines (\n, a \r before it dropped) and hands each whole line on, here and to the copy, without what may be a secret ({@link Redaction}). Of a
     * line longer than {@link #LONGEST} the start is handed on: a person reads it, and the app takes no line without end.
     */
    static final class Lines extends OutputStream {
        /** In bytes. */
        static final int LONGEST = 64 * 1024;

        private final OutputStream copy;
        private final Consumer<String> line;
        private final ByteArrayOutputStream pending = new ByteArrayOutputStream();

        Lines(OutputStream copy, Consumer<String> line) {
            this.copy = copy;
            this.line = line;
        }

        @Override
        public synchronized void write(int b) throws IOException {
            if (b == '\n') {
                emit(true);
            } else {
                keep(new byte[] {(byte) b}, 0, 1);
            }
        }

        @Override
        public synchronized void write(byte[] bytes, int offset, int length) throws IOException {
            int start = offset;
            for (int i = offset; i < offset + length; i++) {
                if (bytes[i] == '\n') {
                    keep(bytes, start, i - start);
                    emit(true);
                    start = i + 1;
                }
            }
            keep(bytes, start, offset + length - start);
        }

        private void keep(byte[] bytes, int offset, int length) {
            pending.write(bytes, offset, Math.min(length, LONGEST - pending.size()));
        }

        @Override
        public synchronized void flush() throws IOException {
            copy.flush();
        }

        @Override
        public synchronized void close() throws IOException {
            if (pending.size() > 0) {
                emit(false);
            }
            copy.flush();
        }

        private void emit(boolean whole) throws IOException {
            String text = Redaction.of(pending.toString(StandardCharsets.UTF_8));
            pending.reset();
            copy.write((whole ? text + "\n" : text).getBytes(StandardCharsets.UTF_8));
            if (text.endsWith("\r")) {
                text = text.substring(0, text.length() - 1);
            }
            line.accept(text);
        }
    }

    /**
     * A download as the step names it: the file's name and where it comes from ("gradle-9.7.1-bin.zip from
     * services.gradle.org"), or only where, when the address names no file (a JDK service's ".../redirect").
     */
    static String fileOf(URI uri) {
        String path = uri.getPath() == null ? "" : uri.getPath();
        String name = path.substring(path.lastIndexOf('/') + 1);
        if (uri.getHost() == null) {
            return name.isEmpty() ? uri.toString() : name;
        }
        return name.contains(".") ? name + " from " + uri.getHost() : "from " + uri.getHost();
    }
}
