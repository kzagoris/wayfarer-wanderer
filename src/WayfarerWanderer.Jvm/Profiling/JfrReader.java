import java.io.BufferedWriter;
import java.io.EOFException;
import java.io.IOException;
import java.io.OutputStreamWriter;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import jdk.jfr.ValueDescriptor;
import jdk.jfr.consumer.RecordedClass;
import jdk.jfr.consumer.RecordedClassLoader;
import jdk.jfr.consumer.RecordedEvent;
import jdk.jfr.consumer.RecordedFrame;
import jdk.jfr.consumer.RecordedMethod;
import jdk.jfr.consumer.RecordedObject;
import jdk.jfr.consumer.RecordedStackTrace;
import jdk.jfr.consumer.RecordedThread;
import jdk.jfr.consumer.RecordingFile;

/**
 * Reads a {@code .jfr} with the JDK's {@link RecordingFile} and writes a bounded text protocol on stdout, a line at a
 * time. Every table is checked against its limit before it grows, and nothing is written past the byte limit: what does
 * not fit is counted in the {@code meta} line. A recording cut off after at least one event is written out with
 * {@code truncated} set. A file that yields no event is refused.
 */
public final class JfrReader {
    /** Kept back of the byte limit for the summaries and the closing lines. */
    private static final long FOOTER_BYTES = 64 * 1024;

    private static final long NATIVE_THREADS = 1L << 48;

    private final Limits limits;
    private final Pass pass;
    private final BufferedWriter out;
    private final Map<FrameKey, Integer> frames = new HashMap<>();
    private final Map<StackKey, Integer> stacks = new HashMap<>();
    private final HashSet<Long> threads = new HashSet<>();
    private final Map<String, Summary> summaries = new HashMap<>();
    private final HashSet<String> strings = new HashSet<>();
    private long droppedFrames;
    private long droppedStacks;
    private long droppedSamples;
    private long droppedEvents;
    private long droppedStrings;
    private long cpuLost;
    private long written;
    private long stackFrames;
    private int samples;
    private int rows;

    private JfrReader(Limits limits, Pass pass, BufferedWriter out) {
        this.limits = limits;
        this.pass = pass;
        this.out = out;
    }

    public static void main(String[] args) throws Exception {
        if (args.length != 8) {
            System.err.println("usage: JfrReader file maxFrames maxStacks maxStackFrames maxSamples maxRows maxStrings maxBytes");
            System.exit(1);
        }
        Path path = Path.of(args[0]);
        Limits limits = new Limits(Integer.parseInt(args[1]), Integer.parseInt(args[2]), Long.parseLong(args[3]), Integer.parseInt(args[4]),
            Integer.parseInt(args[5]), Integer.parseInt(args[6]), Long.parseLong(args[7]));
        BufferedWriter out = new BufferedWriter(new OutputStreamWriter(System.out, StandardCharsets.UTF_8));
        out.write("WJFR\t2\n");
        Pass first = scan(path);
        if (first.read == 0) {
            refuse(out);
        }
        JfrReader reader = new JfrReader(limits, first, out);
        boolean truncated = first.truncated;
        long read = 0;
        try (RecordingFile file = new RecordingFile(path)) {
            while (file.hasMoreEvents()) {
                RecordedEvent event = file.readEvent();
                read++;
                try {
                    reader.onEvent(event);
                } catch (RuntimeException ignored) {
                    reader.droppedEvents++;
                }
            }
        } catch (IOException | RuntimeException ex) {
            if (read == 0) {
                refuse(out);
            }
            truncated = true;
        }
        reader.finish(truncated);
        out.flush();
    }

    private static void refuse(BufferedWriter out) throws IOException {
        out.write("error\tThe recording was cut off before any event could be read.\n");
        out.flush();
        System.exit(2);
    }

    /** What the second pass has to know before its first event: who recorded the file, with which settings, and which
     * allocation events it holds. */
    private static Pass scan(Path path) {
        Pass pass = new Pass();
        try (RecordingFile file = new RecordingFile(path)) {
            while (file.hasMoreEvents()) {
                RecordedEvent event = file.readEvent();
                pass.read++;
                String name = event.getEventType().getName();
                if (name == null) {
                    continue;
                }
                if (name.startsWith("profiler.") || labelled(event, "Async-profiler")) {
                    pass.async = true;
                }
                switch (name) {
                    case "jdk.ObjectAllocationSample" -> pass.allocationSamples = true;
                    case "jdk.ObjectAllocationInNewTLAB", "jdk.ObjectAllocationOutsideTLAB" -> pass.tlabEvents = true;
                    case "jdk.ActiveSetting" -> pass.setting(event);
                    default -> {
                    }
                }
            }
        } catch (IOException | RuntimeException ex) {
            pass.truncated = pass.read > 0;
        }
        return pass;
    }

    private static boolean labelled(RecordedEvent event, String prefix) {
        String label = event.getEventType().getLabel();
        return label != null && label.startsWith(prefix);
    }

    private void onEvent(RecordedEvent event) throws IOException {
        String name = event.getEventType().getName();
        if (name == null) {
            return;
        }
        switch (name) {
            case "jdk.ExecutionSample" -> execution(event);
            case "jdk.NativeMethodSample" -> sample(event, "Native", 1L, 0, null);
            case "jdk.CPUTimeSample" -> cpu(event);
            // async-profiler folds the samples of a thread that stays in one place into one event that says how many.
            case "profiler.WallClockSample" -> sample(event, "Wall", has(event, "samples") ? Math.max(1L, event.getLong("samples")) : 1L, 0, null);
            case "jdk.ObjectAllocationSample" -> sample(event, "Alloc", positive(longField(event, "weight")), 0, className(event, "objectClass"));
            case "jdk.ObjectAllocationInNewTLAB" -> {
                if (!pass.allocationSamples) {
                    sample(event, "Alloc", positive(longField(event, "tlabSize")), 1, className(event, "objectClass"));
                }
            }
            case "jdk.ObjectAllocationOutsideTLAB" -> {
                if (!pass.allocationSamples) {
                    sample(event, "Alloc", positive(longField(event, "allocationSize")), 1, className(event, "objectClass"));
                }
            }
            // Objects still alive at the end were allocated once: beside the allocation events they would be counted twice.
            case "profiler.LiveObject" -> {
                if (!pass.allocationSamples && !pass.tlabEvents) {
                    sample(event, "Alloc", positive(longField(event, "allocationSize")), 1, className(event, "objectClass"));
                }
            }
            // Native malloc is disjoint from Java heap allocation sampling and must not be suppressed beside ObjectAllocationSample.
            case "profiler.Malloc" -> sample(event, "Alloc", positive(longField(event, "size")), 2, "malloc (native)");
            case "jdk.JavaMonitorEnter", "jdk.ThreadPark", "profiler.NativeLock" ->
                sample(event, "Contention", Math.max(0L, event.getDuration().toNanos()), 0, null);
            case "jdk.CPUTimeSamplesLost" -> lost(event);
            case "jdk.GarbageCollection" -> gc(event);
            case "jdk.GCPhasePause", "jdk.GCPhasePauseLevel1", "jdk.GCPhasePauseLevel2", "jdk.GCPhasePauseLevel3", "jdk.GCPhasePauseLevel4" -> pause(event);
            case "jdk.GCHeapSummary" -> heap(event);
            default -> {
            }
        }
        summarize(event, name);
    }

    private void execution(RecordedEvent event) throws IOException {
        String kind = executionKind(pass.async, pass.event, pass.wall, stateOf(event));
        sample(event, kind, 1L, false, false, 0, null, kind.equals("CpuTime") ? pass.interval : -1L);
    }

    /** Which series a {@code jdk.ExecutionSample} belongs to. The JDK's own sampler looks at running Java. async-profiler
     * writes the same event for its CPU engines, with the state {@code STATE_DEFAULT}, and for unbatched wall-clock
     * samples, with the thread's state; its settings name the engine. */
    static String executionKind(boolean async, String event, boolean wall, String state) {
        if (!async) {
            return "Execution";
        }
        if ("wall".equals(event)) {
            return "Wall";
        }
        boolean stateless = state.isEmpty() || state.equals("STATE_DEFAULT");
        if (!stateless && wall) {
            return "Wall";
        }
        if (event == null ? stateless : CPU_EVENTS.contains(event)) {
            return "CpuTime";
        }
        return "Execution";
    }

    private static final Set<String> CPU_EVENTS = Set.of("cpu", "itimer", "ctimer", "cpu-clock", "task-clock", "cycles", "cpu-cycles");

    private static String stateOf(RecordedEvent event) {
        if (!has(event, "state")) {
            return "";
        }
        Object value = event.getValue("state");
        if (value instanceof RecordedObject state) {
            value = state.hasField("name") ? state.getValue("name") : null;
        }
        return value == null ? "" : value.toString();
    }

    private void cpu(RecordedEvent event) throws IOException {
        long period = has(event, "samplingPeriod") ? Math.max(0L, event.getDuration("samplingPeriod").toNanos()) : -1L;
        boolean biased = has(event, "biased") && event.getBoolean("biased");
        boolean failed = has(event, "failed") && event.getBoolean("failed");
        sample(event, "CpuTime", 1L, biased, failed, 0, null, period);
    }

    private void lost(RecordedEvent event) throws IOException {
        long count = positive(longField(event, "lostSamples"));
        if (count == 0) {
            return;
        }
        if (event.getStartTime() == null || !row("lost\t" + epoch(event.getStartTime()) + "\t" + count + "\n")) {
            cpuLost += count;
        }
    }

    private void sample(RecordedEvent event, String kind, long weight, int provenance, String type) throws IOException {
        sample(event, kind, weight, false, false, provenance, type, -1L);
    }

    private void sample(RecordedEvent event, String kind, long weight, boolean biased, boolean failed, int provenance, String type, long period) throws IOException {
        if (weight < 0) {
            return;
        }
        if (samples >= limits.samples) {
            droppedSamples++;
            return;
        }
        Instant start = event.getStartTime();
        if (start == null) {
            return;
        }
        RecordedThread thread = sampledThread(event);
        long threadId = thread == null ? 0L : idOf(thread);
        if (thread != null) {
            rememberThread(thread, threadId);
        }
        int stack = stack(event.getStackTrace());
        if (stack < 0) {
            droppedSamples++;
            return;
        }
        if (!write("sample\t" + kind + "\t" + epoch(start) + "\t" + threadId + "\t" + stack + "\t" + weight + "\t"
            + (period < 0 ? "-" : Long.toString(period)) + "\t" + (biased ? "1" : "0") + "\t" + (failed ? "1" : "0") + "\t"
            + provenance + "\t" + esc(kept(type)) + "\n")) {
            droppedSamples++;
            return;
        }
        samples++;
    }

    private void rememberThread(RecordedThread thread, long threadId) throws IOException {
        if (threads.contains(threadId)) {
            return;
        }
        String name = thread.getJavaName() == null ? thread.getOSName() : thread.getJavaName();
        // Left empty where it has no name of its own, or none that fits: the reader of this names it by its id.
        if (row("thread\t" + threadId + "\t" + (virtual(thread) ? "1" : "0") + "\t" + esc(kept(name)) + "\n")) {
            threads.add(threadId);
        }
    }

    private int stack(RecordedStackTrace trace) throws IOException {
        if (trace == null || trace.getFrames() == null || trace.getFrames().isEmpty()) {
            return emptyStack();
        }
        List<RecordedFrame> recorded = trace.getFrames();
        int[] ids = new int[Math.min(recorded.size(), 4096)];
        for (int i = 0; i < ids.length; i++) {
            int frame = frame(recorded.get(i));
            if (frame < 0) {
                // Reject incomplete stacks rather than splicing callers into a corrupted self-frame.
                droppedFrames++;
                droppedStacks++;
                return -1;
            }
            ids[i] = frame;
        }
        return stack(ids);
    }

    private int emptyStack() throws IOException {
        return stack(new int[0]);
    }

    private int stack(int[] ids) throws IOException {
        StackKey key = new StackKey(ids);
        Integer existing = stacks.get(key);
        if (existing != null) {
            return existing;
        }
        int id = stacks.size();
        if (id >= limits.stacks || stackFrames + ids.length > limits.stackFrames) {
            droppedStacks++;
            return -1;
        }
        StringBuilder line = new StringBuilder("stack\t").append(id).append('\t');
        for (int i = 0; i < ids.length; i++) {
            if (i > 0) {
                line.append(',');
            }
            line.append(ids[i]);
        }
        if (!write(line.append('\n').toString())) {
            droppedStacks++;
            return -1;
        }
        stacks.put(key, id);
        stackFrames += ids.length;
        return id;
    }

    private int frame(RecordedFrame frame) throws IOException {
        if (frame == null) {
            return -1;
        }
        RecordedMethod method = frame.getMethod();
        String methodName = method == null || method.getName() == null || method.getName().isBlank() ? "unknown" : method.getName();
        String descriptor = method == null || method.getDescriptor() == null || method.getDescriptor().isBlank() ? "()V" : method.getDescriptor();
        RecordedClass type = method == null ? null : method.getType();
        String className = type == null || type.getName() == null ? "" : type.getName();
        long loader = loaderId(type);
        int line = lineOf(frame);
        int bci = bciOf(frame);
        if (!keep(className) || !keep(methodName) || !keep(descriptor)) {
            return -1;
        }
        FrameKey key = new FrameKey(loader, className, methodName, descriptor, line, bci);
        Integer existing = frames.get(key);
        if (existing != null) {
            return existing;
        }
        int id = frames.size();
        if (id >= limits.frames || !write("frame\t" + id + "\t" + loader + "\t" + esc(className) + "\t" + esc(methodName) + "\t" + esc(descriptor) + "\t" + line + "\t" + bci + "\t\n")) {
            return -1;
        }
        frames.put(key, id);
        return id;
    }

    private void gc(RecordedEvent event) throws IOException {
        if (!has(event, "gcId") || event.getStartTime() == null) {
            return;
        }
        String name = text(event, "name", "GC");
        String cause = text(event, "cause", "Unknown");
        long pauses = duration(event, "sumOfPauses");
        row("gc\t" + event.getLong("gcId") + "\t" + esc(kept(name)) + "\t" + esc(kept(cause)) + "\t" + epoch(event.getStartTime()) + "\t"
            + Math.max(0L, event.getDuration().toNanos()) + "\t" + pauses + "\n");
    }

    private void pause(RecordedEvent event) throws IOException {
        if (!has(event, "gcId") || event.getStartTime() == null) {
            return;
        }
        String name = text(event, "name", "pause");
        row("pause\t" + event.getLong("gcId") + "\t" + esc(kept(name)) + "\t" + epoch(event.getStartTime()) + "\t"
            + Math.max(0L, event.getDuration().toNanos()) + "\n");
    }

    private void heap(RecordedEvent event) throws IOException {
        if (!has(event, "gcId") || !has(event, "heapUsed")) {
            return;
        }
        String when = text(event, "when", "");
        row("heap\t" + event.getLong("gcId") + "\t" + esc(when) + "\t" + Math.max(0L, event.getLong("heapUsed")) + "\n");
    }

    private void summarize(RecordedEvent event, String name) throws IOException {
        if (!keep(name)) {
            droppedEvents++;
            return;
        }
        String label = event.getEventType().getLabel();
        if (label == null || label.isBlank()) {
            label = name;
        }
        Summary summary = summaries.get(name);
        if (summary == null) {
            if (!keep(label)) {
                label = name;
            }
            summary = new Summary(name, label);
            summaries.put(name, summary);
        }
        summary.count++;
        summary.duration += Math.max(0L, event.getDuration().toNanos());
        // The last quarter of the rows is the collector's, the threads' and the lost samples', which the charts need.
        if (rows >= limits.rows - limits.rows / 4) {
            droppedEvents++;
            return;
        }
        Instant start = event.getStartTime();
        long time = start == null ? 0L : epoch(start);
        RecordedThread thread = sampledThread(event);
        String threadId = thread == null ? "-" : Long.toString(idOf(thread));
        row("row\t" + esc(name) + "\t" + time + "\t" + threadId + "\t" + Math.max(0L, event.getDuration().toNanos()) + "\t" + esc(fields(event)) + "\n");
    }

    private void finish(boolean truncated) throws IOException {
        long footer = 0;
        for (Summary summary : summaries.values()) {
            String line = "event\t" + esc(summary.type) + "\t" + esc(summary.label) + "\t" + summary.count + "\t" + summary.duration + "\n";
            footer += bytes(line);
            if (footer > limits.bytes / 8) {
                droppedEvents += summary.count;
                continue;
            }
            out.write(line);
        }
        out.write("meta\t" + (truncated ? "1" : "0") + "\t" + droppedFrames + "\t" + droppedStacks + "\t" + droppedSamples + "\t"
            + droppedEvents + "\t" + droppedStrings + "\t" + cpuLost + "\n");
        out.write("end\n");
    }

    /** One of the rows that are neither a frame, a stack nor a sample, all under one limit. */
    private boolean row(String line) throws IOException {
        if (rows >= limits.rows || !write(line)) {
            droppedEvents++;
            return false;
        }
        rows++;
        return true;
    }

    /** Writes a line while the byte limit has room for it and for the closing lines. */
    private boolean write(String line) throws IOException {
        long bytes = bytes(line);
        if (written + bytes > limits.bytes - Math.min(FOOTER_BYTES, limits.bytes / 4)) {
            return false;
        }
        written += bytes;
        out.write(line);
        return true;
    }

    private static long bytes(String line) {
        long bytes = line.length();
        for (int i = 0; i < line.length(); i++) {
            char c = line.charAt(i);
            if (c >= 0x80) {
                bytes += c >= 0x800 ? 2 : 1;
            }
        }
        return bytes;
    }

    /** A name as it is written: itself while the string limit has room for it, else nothing. */
    private String kept(String text) {
        return text != null && !text.isBlank() && keep(text) ? text : "";
    }

    private static String fields(RecordedEvent event) {
        StringBuilder text = new StringBuilder();
        int kept = 0;
        for (ValueDescriptor field : event.getEventType().getFields()) {
            String name = field.getName();
            if (name.equals("stackTrace") || name.equals("eventThread") || name.equals("sampledThread")) {
                continue;
            }
            Object value = event.getValue(name);
            if (value == null || value instanceof RecordedStackTrace || value instanceof RecordedThread) {
                continue;
            }
            String shown;
            if (value instanceof RecordedClass recordedClass) {
                shown = recordedClass.getName();
            } else if (value instanceof Duration duration) {
                shown = Long.toString(duration.toNanos());
            } else if (value instanceof RecordedObject) {
                continue;
            } else {
                shown = String.valueOf(value);
            }
            if (shown == null || shown.isEmpty()) {
                continue;
            }
            if (shown.length() > 120) {
                shown = shown.substring(0, 120);
            }
            if (kept > 0) {
                text.append(';');
            }
            text.append(name).append('=').append(shown.replace(';', ',').replace('\n', ' '));
            if (++kept == 8) {
                break;
            }
        }
        return text.toString();
    }

    private boolean keep(String text) {
        if (text == null || text.isEmpty() || strings.contains(text)) {
            return text == null || text.isEmpty() || strings.contains(text);
        }
        if (strings.size() >= limits.strings) {
            droppedStrings++;
            return false;
        }
        strings.add(text);
        return true;
    }

    private static RecordedThread sampledThread(RecordedEvent event) {
        if (has(event, "sampledThread") && event.getValue("sampledThread") instanceof RecordedThread sampled) {
            return sampled;
        }
        return event.getThread();
    }

    /** A thread's Java id, or for a thread of the VM's or of native code, which has none, its id of the system's past
     * every Java id. */
    private static long idOf(RecordedThread thread) {
        long java = thread.getJavaThreadId();
        return java > 0 ? java : NATIVE_THREADS + Math.max(0L, thread.getOSThreadId());
    }

    private static boolean virtual(RecordedThread thread) {
        try {
            Method method = thread.getClass().getMethod("isVirtual");
            Object value = method.invoke(thread);
            return value instanceof Boolean flag && flag;
        } catch (ReflectiveOperationException ignored) {
            return false;
        }
    }

    private static long loaderId(RecordedClass type) {
        if (type == null) {
            return 0L;
        }
        RecordedClassLoader loader = type.getClassLoader();
        if (loader == null || "bootstrap".equals(loader.getName())) {
            return 0L;
        }
        return loader.getId();
    }

    private static int lineOf(RecordedFrame frame) {
        try {
            int line = frame.getLineNumber();
            return line < -1 ? -1 : line;
        } catch (RuntimeException ex) {
            return -1;
        }
    }

    private static int bciOf(RecordedFrame frame) {
        try {
            int bci = frame.getBytecodeIndex();
            return bci < -1 ? -1 : bci;
        } catch (RuntimeException ex) {
            return -1;
        }
    }

    private static String className(RecordedEvent event, String field) {
        if (!has(event, field) || !(event.getValue(field) instanceof RecordedClass type) || type.getName() == null) {
            return null;
        }
        return type.getName();
    }

    private static long positive(long value) {
        return value < 0 ? 0L : value;
    }

    private static long longField(RecordedEvent event, String name) {
        return has(event, name) ? event.getLong(name) : 0L;
    }

    private static long duration(RecordedEvent event, String name) {
        if (!has(event, name)) {
            return 0L;
        }
        try {
            return Math.max(0L, event.getDuration(name).toNanos());
        } catch (RuntimeException ex) {
            return 0L;
        }
    }

    private static String text(RecordedEvent event, String name, String fallback) {
        if (!has(event, name)) {
            return fallback;
        }
        String value = event.getString(name);
        return value == null || value.isBlank() ? fallback : value;
    }

    private static boolean has(RecordedEvent event, String name) {
        return event.getEventType().getField(name) != null;
    }

    private static long epoch(Instant time) {
        return Math.addExact(Math.multiplyExact(time.getEpochSecond(), 1_000_000_000L), time.getNano());
    }

    private static String esc(String text) {
        if (text == null || text.isEmpty()) {
            return "";
        }
        return text.replace("\\", "\\\\").replace("\t", "\\t").replace("\n", "\\n").replace("\r", "\\r");
    }

    private record Limits(int frames, int stacks, long stackFrames, int samples, int rows, int strings, long bytes) {
    }

    private static final class Pass {
        private long read;
        private boolean truncated;
        private boolean allocationSamples;
        private boolean tlabEvents;
        private boolean async;
        private String event;
        private boolean wall;
        private long interval = -1L;

        /** Keeps the settings async-profiler names its engine with. The JDK's own settings use none of these names. */
        private void setting(RecordedEvent setting) {
            if (!has(setting, "name") || !has(setting, "value")) {
                return;
            }
            String value = setting.getString("value");
            if (value == null || value.isBlank()) {
                return;
            }
            switch (String.valueOf(setting.getString("name"))) {
                case "event" -> event = value;
                case "wall" -> wall = number(value) >= 0;
                case "interval" -> interval = number(value) > 0 ? number(value) : -1L;
                default -> {
                }
            }
        }

        private static long number(String value) {
            try {
                return Long.parseLong(value.trim());
            } catch (NumberFormatException ex) {
                return -1L;
            }
        }
    }

    private static final class Summary {
        private final String type;
        private final String label;
        private long count;
        private long duration;

        private Summary(String type, String label) {
            this.type = type;
            this.label = label;
        }
    }

    private record FrameKey(long loader, String className, String method, String descriptor, int line, int bci) {
    }

    private static final class StackKey {
        private final int[] frames;
        private final int hash;

        private StackKey(int[] frames) {
            this.frames = frames;
            this.hash = Arrays.hashCode(frames);
        }

        @Override
        public boolean equals(Object other) {
            return other instanceof StackKey key && Arrays.equals(frames, key.frames);
        }

        @Override
        public int hashCode() {
            return hash;
        }
    }
}
