package wayfarer.preview.samples;

import javafx.scene.control.Label;

/** A control of the project's own that writes to standard output while it is made. */
public final class NoisyLabel extends Label {
    public NoisyLabel() {
        System.out.println("noise on standard output");
        System.out.print("{\"kind\":");
        System.out.flush();
    }
}
