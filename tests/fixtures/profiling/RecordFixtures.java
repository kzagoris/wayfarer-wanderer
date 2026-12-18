import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.TreeSet;
import java.util.concurrent.locks.LockSupport;
import jdk.jfr.Configuration;
import jdk.jfr.EventType;
import jdk.jfr.FlightRecorder;
import jdk.jfr.Recording;
import jdk.jfr.consumer.RecordedEvent;
import jdk.jfr.consumer.RecordedFrame;
import jdk.jfr.consumer.RecordedMethod;
import jdk.jfr.consumer.RecordedStackTrace;
import jdk.jfr.consumer.RecordingFile;

/** Small deterministic JFR fixtures for the profiler tests. Run from the directory that contains SampleKt.class. */
public final class RecordFixtures {
    private static volatile int sink;

    private RecordFixtures() {
    }

    public static void main(String[] args) throws Exception {
        Path out = Path.of(args.length == 0 ? "." : args[0]);
        Files.createDirectories(out);
        cpu(out.resolve("cpu-loop.jfr"));
        allocations(out.resolve("allocations.jfr"));
        gc(out.resolve("gc-pauses.jfr"));
        contention(out.resolve("contention.jfr"));
        names(out.resolve("kotlin-names.jfr"));
        truncate(out.resolve("cpu-loop.jfr"), out.resolve("truncated-tail.jfr"));
        truncateSecond(out.resolve("cpu-loop.jfr"), out.resolve("truncated-second-chunk.jfr"));
    }

    private static void cpu(Path path) throws Exception {
        recordUntil(path, new String[] {"jdk.ExecutionSample"}, () -> spin(Duration.ofMillis(300)), "jdk.ExecutionSample");
    }

    private static void allocations(Path path) throws Exception {
        recordUntil(path, new String[] {"jdk.ObjectAllocationSample"}, () -> {
            List<byte[]> kept = new ArrayList<>();
            for (int i = 0; i < 20_000; i++) {
                kept.add(new byte[128]);
            }
            sink = kept.size();
            kept.clear();
        }, "jdk.ObjectAllocationSample");
    }

    private static void gc(Path path) throws Exception {
        recordUntil(path, new String[] {"jdk.GarbageCollection", "jdk.GCPhasePause", "jdk.GCHeapSummary"}, () -> {
            byte[] garbage = new byte[4_000_000];
            sink = garbage.length;
            garbage = null;
            System.gc();
        }, "jdk.GarbageCollection", "jdk.GCPhasePause");
    }

    private static void contention(Path path) throws Exception {
        recordUntil(path, new String[] {"jdk.JavaMonitorEnter", "jdk.ThreadPark"}, () -> {
            Object lock = new Object();
            Thread holder = new Thread(() -> {
                synchronized (lock) {
                    LockSupport.parkNanos(Duration.ofMillis(40).toNanos());
                }
            });
            holder.start();
            try {
                holder.join(5);
                synchronized (lock) {
                    sink++;
                }
                holder.join();
            } catch (InterruptedException e) {
                throw new IllegalStateException(e);
            }
            LockSupport.parkNanos(Duration.ofMillis(20).toNanos());
        }, "jdk.JavaMonitorEnter", "jdk.ThreadPark");
    }

    private static void names(Path path) throws Exception {
        IllegalStateException last = null;
        for (int attempt = 0; attempt < 6; attempt++) {
            record(path, new String[] {"jdk.ExecutionSample"}, () -> {
                try {
                    Class<?> kt = Class.forName("SampleKt");
                    kt.getMethod("compute$default", int.class, int.class, Object.class).invoke(null, 1, 0, null);
                    kt.getMethod("invokeSuspend", Object.class).invoke(null, "done");
                    kt.getMethod("lambda$compute$0").invoke(null);
                    kt.getMethod("compute$lambda$0").invoke(null);
                } catch (ReflectiveOperationException e) {
                    throw new IllegalStateException(e);
                }
                runLambda();
            });
            try {
                requireEvents(path, "jdk.ExecutionSample");
                requireFrames(path);
                return;
            } catch (IllegalStateException failed) {
                last = failed;
            }
        }
        throw last;
    }

    private static void runLambda() {
        Runnable runnable = () -> spin(Duration.ofMillis(1000));
        runnable.run();
    }

    private static void spin(Duration duration) {
        long end = System.nanoTime() + duration.toNanos();
        int value = 0;
        while (System.nanoTime() < end) {
            value = (value * 1664525) + 1013904223;
        }
        sink = value;
    }

    // The profile configuration is what turns method sampling on. Enabling jdk.ExecutionSample on an empty
    // recording sets the event without starting that sampler, so this JDK writes a chunk and no samples.
    private static void record(Path path, String[] keep, Runnable work) throws Exception {
        Set<String> names = new HashSet<>(Arrays.asList(keep));
        try (Recording recording = new Recording(Configuration.getConfiguration("profile"))) {
            for (EventType type : FlightRecorder.getFlightRecorder().getEventTypes()) {
                if (!names.contains(type.getName())) {
                    recording.disable(type.getName());
                }
            }
            recording.start();
            // The sampler thread is not running on the first ticks of a recording. Waiting here is what gets a sample
            // into a short fixture instead of an empty chunk.
            Thread.sleep(100);
            work.run();
            recording.stop();
            recording.dump(path);
        }
        long size = Files.size(path);
        if (size < 68 || size > 150_000) {
            throw new IllegalStateException(path + " is " + size + " bytes");
        }
    }

    private static void recordUntil(Path path, String[] keep, Runnable work, String... required) throws Exception {
        IllegalStateException last = null;
        for (int attempt = 0; attempt < 6; attempt++) {
            record(path, keep, work);
            try {
                requireEvents(path, required);
                return;
            } catch (IllegalStateException failed) {
                last = failed;
            }
        }
        throw last;
    }

    private static void requireEvents(Path path, String... names) throws Exception {
        Set<String> found = eventNames(path);
        List<String> missing = new ArrayList<>();
        for (String name : names) {
            if (!found.contains(name)) {
                missing.add(name);
            }
        }
        if (!missing.isEmpty()) {
            throw new IllegalStateException(path.getFileName() + " missing " + missing + " had " + found);
        }
        System.out.println(path.getFileName() + " " + Files.size(path) + " bytes " + found);
    }

    private static void requireFrames(Path path) throws Exception {
        Set<String> frames = new TreeSet<>();
        try (RecordingFile file = new RecordingFile(path)) {
            while (file.hasMoreEvents()) {
                RecordedEvent event = file.readEvent();
                if (!event.getEventType().getName().equals("jdk.ExecutionSample")) {
                    continue;
                }
                RecordedStackTrace stack = event.getStackTrace();
                if (stack == null) {
                    continue;
                }
                for (RecordedFrame frame : stack.getFrames()) {
                    RecordedMethod method = frame.getMethod();
                    if (method == null || method.getType() == null) {
                        continue;
                    }
                    frames.add(method.getType().getName() + "." + method.getName());
                }
            }
        }
        List<String> need = List.of(
                "SampleKt.compute$default",
                "SampleKt.invokeSuspend",
                "SampleKt.lambda$compute$0",
                "SampleKt.compute$lambda$0");
        List<String> missing = need.stream().filter(name -> !frames.contains(name)).toList();
        boolean javaLambda = frames.stream().anyMatch(frame -> frame.startsWith("RecordFixtures.lambda$"));
        if (!missing.isEmpty() || !javaLambda) {
            throw new IllegalStateException(path.getFileName() + " frames missing " + missing + " javaLambda=" + javaLambda + " had " + frames);
        }
        System.out.println(path.getFileName() + " frames " + frames);
    }

    private static Set<String> eventNames(Path path) throws IOException {
        Set<String> found = new TreeSet<>();
        try (RecordingFile file = new RecordingFile(path)) {
            while (file.hasMoreEvents()) {
                found.add(file.readEvent().getEventType().getName());
            }
        }
        return found;
    }

    private static void truncate(Path src, Path dest) throws Exception {
        byte[] all = Files.readAllBytes(src);
        if (all.length < 68 || all[0] != 'F' || all[1] != 'L' || all[2] != 'R' || all[3] != 0) {
            throw new IllegalStateException(src + " is not a JFR file");
        }
        long chunk = ByteBuffer.wrap(all, 8, 8).order(ByteOrder.BIG_ENDIAN).getLong();
        if (chunk < 68 || chunk > all.length) {
            throw new IllegalStateException("chunk " + chunk + " file " + all.length);
        }
        int cut = (int) (chunk / 2);
        Files.write(dest, Arrays.copyOf(all, cut));
        try (RecordingFile file = new RecordingFile(dest)) {
            while (file.hasMoreEvents()) {
                file.readEvent();
            }
            throw new IllegalStateException("truncated recording was read whole");
        } catch (IllegalStateException failed) {
            throw failed;
        } catch (Exception expected) {
            System.out.println(dest.getFileName() + " " + cut + " bytes refused: " + expected.getClass().getSimpleName());
        }
    }

    /** One complete chunk, then the same chunk cut in half, so a reader can keep the prefix. */
    private static void truncateSecond(Path src, Path dest) throws Exception {
        byte[] all = Files.readAllBytes(src);
        if (all.length < 68 || all[0] != 'F' || all[1] != 'L' || all[2] != 'R' || all[3] != 0) {
            throw new IllegalStateException(src + " is not a JFR file");
        }
        long chunk = ByteBuffer.wrap(all, 8, 8).order(ByteOrder.BIG_ENDIAN).getLong();
        if (chunk < 68 || chunk > all.length) {
            throw new IllegalStateException("chunk " + chunk + " file " + all.length);
        }
        int cut = (int) (chunk / 2);
        byte[] out = Arrays.copyOf(all, (int) chunk + cut);
        System.arraycopy(all, 0, out, (int) chunk, cut);
        Files.write(dest, out);
        int events = 0;
        try (RecordingFile file = new RecordingFile(dest)) {
            while (file.hasMoreEvents()) {
                file.readEvent();
                events++;
            }
        } catch (IllegalStateException failed) {
            throw failed;
        } catch (Exception expected) {
            System.out.println(dest.getFileName() + " prefix " + events + " then " + expected.getClass().getSimpleName());
        }
        if (events <= 0) {
            throw new IllegalStateException(dest.getFileName() + " kept no event from the complete chunk");
        }
    }

}
