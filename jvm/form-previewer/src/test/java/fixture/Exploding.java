package fixture;

import javax.swing.JComponent;

/** A module's own component whose constructor fails: the preview draws it as a placeholder instead. */
public class Exploding extends JComponent {
    private static final long serialVersionUID = 1L;

    public Exploding() {
        throw new IllegalStateException("The dial is not calibrated");
    }
}
