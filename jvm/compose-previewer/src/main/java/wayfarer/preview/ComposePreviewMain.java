package wayfarer.preview;

import java.lang.reflect.InvocationTargetException;

/**
 * Wayfarer's Compose previewer: draws a Kotlin file's {@code @Preview} functions with the module's own Compose for
 * Desktop, offscreen, and answers each with a PNG. It runs on the module's JDK with the module's runtime classpath and
 * built classes beside its jar ({@code java -cp compose-previewer.jar<sep><classpath> wayfarer.preview.ComposePreviewMain})
 * and speaks the preview wire ({@link Wire}'s replies, {@link ComposeRequests}' requests) on standard input and output
 * through the loop every previewer shares ({@link Preview}). Standard output is the protocol's alone: anything else
 * written to it, the project's own code included, goes to standard error. It ends when its input does.
 */
public final class ComposePreviewMain {
    private ComposePreviewMain() {
    }

    public static void main(String[] args) throws Exception {
        Preview.run(new ComposeRequests().requests(), ComposePreviewMain::start);
    }

    /** Compose for Desktop found on the classpath; else a drawing that says why it could not be. */
    @SuppressWarnings("unchecked")
    private static Preview.Drawing<ComposeRequests.Request> start() {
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
            return (Preview.Drawing<ComposeRequests.Request>) Class.forName("wayfarer.preview.ComposeRenderer").getDeclaredConstructor().newInstance();
        } catch (InvocationTargetException error) {
            Throwable cause = error.getCause() != null ? error.getCause() : error;
            cause.printStackTrace();
            return unavailable("Compose could not start: " + (cause.getMessage() != null ? cause.getMessage() : cause.getClass().getSimpleName()));
        } catch (ReflectiveOperationException | LinkageError error) {
            error.printStackTrace();
            return unavailable("Compose could not start: " + error);
        }
    }

    private static Preview.Drawing<ComposeRequests.Request> unavailable(String why) {
        System.err.println(why);
        return request -> Wire.Reply.nothing(request.sequence(), request.scale(), why);
    }
}
