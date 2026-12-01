package wayfarer.preview;

import java.io.BufferedWriter;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.lang.reflect.InvocationTargetException;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

/**
 * Wayfarer's FXML previewer: draws the .fxml file it is sent with the project's own JavaFX, offscreen, and answers with
 * a PNG and its elements' boxes. It runs on the project's JDK with the project's runtime classpath beside its jar
 * ({@code java -cp fxml-previewer.jar<sep><classpath> wayfarer.preview.FxmlPreviewMain}) and speaks the preview wire
 * ({@link Wire}) on standard input and output. Standard output is the protocol's alone: anything else written to it,
 * the project's own code included, goes to standard error. It ends when its input does.
 */
public final class FxmlPreviewMain {
    private FxmlPreviewMain() {
    }

    public static void main(String[] args) throws Exception {
        Writer protocol = new BufferedWriter(new OutputStreamWriter(new FileOutputStream(FileDescriptor.out), StandardCharsets.UTF_8));
        System.setOut(System.err);
        Thread.setDefaultUncaughtExceptionHandler((thread, error) -> {
            error.printStackTrace();
            System.err.println("The previewer failed: " + error.getClass().getSimpleName() + ": " + error.getMessage());
        });
        Requests requests = new Requests();
        Thread reader = new Thread(() -> requests.read(new InputStreamReader(System.in, StandardCharsets.UTF_8)), "preview requests");
        reader.setDaemon(true);
        reader.start();
        Drawing drawing = Drawing.start();
        for (Wire.Request request = requests.next(); request != null; request = requests.next()) {
            Wire.answer(protocol, drawing.draw(request));
        }
        drawing.stop();
        System.exit(0);
    }

    /** What draws a request: JavaFX, or a reason there is nothing to draw with. */
    interface Drawing {
        Wire.Reply draw(Wire.Request request);

        default void stop() {
        }

        /** JavaFX started, without a window; else a drawing that says why it could not be. */
        static Drawing start() {
            ClassLoader classes = FxmlPreviewMain.class.getClassLoader();
            try {
                Class.forName("javafx.application.Platform", false, classes);
                Class.forName("javafx.fxml.FXMLLoader", false, classes);
            } catch (ClassNotFoundException | LinkageError error) {
                return unavailable("JavaFX is not on the project's runtime classpath, so the preview cannot draw. "
                        + "Add javafx-controls and javafx-fxml to the project's dependencies.");
            }
            try {
                // Loaded by name, so nothing of JavaFX is linked before it is known to be there.
                return (Drawing) Class.forName("wayfarer.preview.FxmlRenderer").getDeclaredConstructor().newInstance();
            } catch (InvocationTargetException error) {
                Throwable cause = error.getCause() != null ? error.getCause() : error;
                cause.printStackTrace();
                return unavailable("JavaFX could not start: " + (cause.getMessage() != null ? cause.getMessage() : cause.getClass().getSimpleName())
                        + displayHint());
            } catch (ReflectiveOperationException | LinkageError error) {
                error.printStackTrace();
                return unavailable("JavaFX could not start: " + error);
            }
        }

        private static Drawing unavailable(String why) {
            System.err.println(why);
            return request -> Wire.Reply.nothing(request.sequence(), request.scale(), why);
        }

        /** On Linux, JavaFX needs a display even to draw offscreen. */
        private static String displayHint() {
            boolean linux = System.getProperty("os.name", "").toLowerCase(Locale.ROOT).contains("linux");
            boolean display = System.getenv("DISPLAY") != null || System.getenv("WAYLAND_DISPLAY") != null;
            return linux && !display ? ". JavaFX needs a display (X11 or Wayland) to draw; without one, run under xvfb-run." : "";
        }
    }
}
