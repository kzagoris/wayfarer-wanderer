package wayfarer.standin;

import java.nio.file.Files;
import java.nio.file.Path;

/** A project class whose name collides with the previewer's stand-in: must never be loaded or constructed. */
public class Form {
    static {
        mark("standin-clinit");
    }

    public Form() {
        mark("standin-ctor");
    }

    private static void mark(String phase) {
        String marker = System.getProperty("wayfarer.studentMarker");
        if (marker != null && !marker.isBlank()) {
            try {
                Files.writeString(Path.of(marker), phase);
            } catch (Exception ignored) {
            }
        }
    }
}
