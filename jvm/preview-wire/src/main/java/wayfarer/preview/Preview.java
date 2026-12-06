package wayfarer.preview;

import java.io.BufferedWriter;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.util.function.Supplier;

/**
 * The stdio loop every previewer under jvm/ runs: standard output is the protocol's alone (anything else written to it,
 * the project's own code included, goes to standard error), requests are read on a thread of their own, and each is
 * drawn and answered until the input ends.
 */
final class Preview {
    private Preview() {
    }

    /** What draws a request: a previewer's renderer, or a reason there is nothing to draw with. */
    interface Drawing<T> {
        Wire.Reply draw(T request) throws Exception;

        default void stop() {
        }
    }

    /**
     * Runs the previewer: the protocol is standard output, the requests are drawn as they come, and it ends when its
     * input does. The drawing is started after the protocol takes standard output, so nothing it prints can reach it.
     */
    static <T> void run(Requests<T> requests, Supplier<? extends Drawing<T>> start) throws Exception {
        Writer protocol = new BufferedWriter(new OutputStreamWriter(new FileOutputStream(FileDescriptor.out), StandardCharsets.UTF_8));
        System.setOut(System.err);
        Thread.setDefaultUncaughtExceptionHandler((thread, error) -> {
            error.printStackTrace();
            System.err.println("The previewer failed: " + error.getClass().getSimpleName() + ": " + error.getMessage());
        });
        Thread reader = new Thread(() -> requests.read(new InputStreamReader(System.in, StandardCharsets.UTF_8)), "preview requests");
        reader.setDaemon(true);
        reader.start();
        Drawing<T> drawing = start.get();
        for (T request = requests.next(); request != null; request = requests.next()) {
            Wire.answer(protocol, drawing.draw(request));
        }
        drawing.stop();
        System.exit(0);
    }
}
