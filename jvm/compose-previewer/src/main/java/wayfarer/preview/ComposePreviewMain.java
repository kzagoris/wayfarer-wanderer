package wayfarer.preview;

import java.io.BufferedWriter;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.lang.reflect.InvocationTargetException;
import java.nio.charset.StandardCharsets;

/**
 * Wayfarer's Compose previewer: draws a Kotlin file's {@code @Preview} functions with the module's own Compose for
 * Desktop, offscreen, and answers each with a PNG. It runs on the module's JDK with the module's runtime classpath and
 * built classes beside its jar ({@code java -cp compose-previewer.jar<sep><classpath> wayfarer.preview.ComposePreviewMain})
 * and speaks the preview wire ({@link Wire}'s replies, {@link ComposeRequests}' requests) on standard input and output.
 * Standard output is the protocol's alone: anything else written to it, the project's own code included, goes to
 * standard error. It ends when its input does.
 */
public final class ComposePreviewMain {
    private ComposePreviewMain() {
    }

    public static void main(String[] args) throws Exception {
        Writer protocol = new BufferedWriter(new OutputStreamWriter(new FileOutputStream(FileDescriptor.out), StandardCharsets.UTF_8));
        System.setOut(System.err);
        Thread.setDefaultUncaughtExceptionHandler((thread, error) -> {
            error.printStackTrace();
            System.err.println("The previewer failed: " + error.getClass().getSimpleName() + ": " + error.getMessage());
        });
        ComposeRequests requests = new ComposeRequests();
        Thread reader = new Thread(() -> requests.read(new InputStreamReader(System.in, StandardCharsets.UTF_8)), "preview requests");
        reader.setDaemon(true);
        reader.start();
        Drawing drawing = Drawing.start();
        for (ComposeRequests.Request request = requests.next(); request != null; request = requests.next()) {
            Wire.answer(protocol, drawing.draw(request));
        }
        System.exit(0);
    }

    /** What draws a request: Compose, or a reason there is nothing to draw with. */
    interface Drawing {
        Wire.Reply draw(ComposeRequests.Request request);

        /** Compose for Desktop found on the classpath; else a drawing that says why it could not be. */
        static Drawing start() {
            ClassLoader classes = ComposePreviewMain.class.getClassLoader();
            try {
                Class.forName("androidx.compose.ui.ImageComposeScene", false, classes);
                Class.forName("androidx.compose.runtime.Composer", false, classes);
                Class.forName("org.jetbrains.skia.Image", false, classes);
            } catch (ClassNotFoundException | LinkageError error) {
                return unavailable("Compose for Desktop is not on the module's runtime classpath, so its previews cannot draw. "
                        + "Add compose.desktop.currentOs to the module's dependencies.");
            }
            try {
                // Loaded by name, so nothing of Compose is linked before it is known to be there.
                return (Drawing) Class.forName("wayfarer.preview.ComposeRenderer").getDeclaredConstructor().newInstance();
            } catch (InvocationTargetException error) {
                Throwable cause = error.getCause() != null ? error.getCause() : error;
                cause.printStackTrace();
                return unavailable("Compose could not start: " + (cause.getMessage() != null ? cause.getMessage() : cause.getClass().getSimpleName()));
            } catch (ReflectiveOperationException | LinkageError error) {
                error.printStackTrace();
                return unavailable("Compose could not start: " + error);
            }
        }

        private static Drawing unavailable(String why) {
            System.err.println(why);
            return request -> Wire.Reply.nothing(request.sequence(), request.scale(), why);
        }
    }
}
