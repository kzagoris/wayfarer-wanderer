package wayfarer.preview;

import java.io.BufferedWriter;
import java.io.FileDescriptor;
import java.io.FileOutputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;

/**
 * Wayfarer's form previewer: draws the IntelliJ GUI Designer form (.form) it is sent, headless and in Metal, and answers
 * with a PNG and its components' boxes. It runs on the module's runtime JDK with the module's runtime classpath and
 * built classes after its jar ({@code java -Djava.awt.headless=true -cp form-previewer.jar<sep><classpath>
 * wayfarer.preview.FormPreviewMain}), so the module's own components draw, and speaks the preview wire ({@link Wire}) on
 * standard input and output: the FXML previewer's request (its {@code resourceRoots} the folders nested forms, icons and
 * bundles are found in), newest first. Standard output is the protocol's alone: anything else written to it, a
 * component's own code included, goes to standard error. It ends when its input does.
 */
public final class FormPreviewMain {
    private FormPreviewMain() {
    }

    public static void main(String[] args) throws Exception {
        Writer protocol = new BufferedWriter(new OutputStreamWriter(new FileOutputStream(FileDescriptor.out), StandardCharsets.UTF_8));
        System.setOut(System.err);
        Thread.setDefaultUncaughtExceptionHandler((thread, error) -> {
            error.printStackTrace();
            System.err.println("The previewer failed: " + error.getClass().getSimpleName() + ": " + error.getMessage());
        });
        // Swing draws with no display, before anything of AWT starts; text is smoothed as on a desktop.
        System.setProperty("java.awt.headless", "true");
        if (System.getProperty("awt.useSystemAAFontSettings") == null) {
            System.setProperty("awt.useSystemAAFontSettings", "on");
        }
        Requests requests = new Requests();
        Thread reader = new Thread(() -> requests.read(new InputStreamReader(System.in, StandardCharsets.UTF_8)), "preview requests");
        reader.setDaemon(true);
        reader.start();
        FormRenderer renderer = new FormRenderer();
        for (Wire.Request request = requests.next(); request != null; request = requests.next()) {
            Wire.answer(protocol, renderer.draw(request));
        }
        System.exit(0);
    }
}
