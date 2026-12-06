package wayfarer.preview;

import java.lang.reflect.InvocationTargetException;
import java.util.Locale;

/**
 * Wayfarer's FXML previewer: draws the .fxml file it is sent with the project's own JavaFX, offscreen, and answers with
 * a PNG and its elements' boxes. It runs on the project's JDK with the project's runtime classpath beside its jar
 * ({@code java -cp fxml-previewer.jar<sep><classpath> wayfarer.preview.FxmlPreviewMain}) and speaks the preview wire
 * ({@link Wire}) on standard input and output through the loop every previewer shares ({@link Preview}). Standard output
 * is the protocol's alone: anything else written to it, the project's own code included, goes to standard error. It ends
 * when its input does.
 */
public final class FxmlPreviewMain {
    private FxmlPreviewMain() {
    }

    public static void main(String[] args) throws Exception {
        Preview.run(new Requests<>(Wire::request, new Requests.Latest<>()), FxmlPreviewMain::start);
    }

    /** JavaFX started, without a window; else a drawing that says why it could not be. */
    @SuppressWarnings("unchecked")
    private static Preview.Drawing<Wire.Request> start() {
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
            return (Preview.Drawing<Wire.Request>) Class.forName("wayfarer.preview.FxmlRenderer").getDeclaredConstructor().newInstance();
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

    private static Preview.Drawing<Wire.Request> unavailable(String why) {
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
