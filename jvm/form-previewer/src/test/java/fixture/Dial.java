package fixture;

import java.awt.Color;
import java.awt.Dimension;
import java.awt.Graphics;
import javax.swing.JComponent;

/** A module's own built component: it fills itself with pure red, so the test sees it drawn. */
public class Dial extends JComponent {
    private static final long serialVersionUID = 1L;

    @Override
    public Dimension getPreferredSize() {
        return new Dimension(80, 30);
    }

    @Override
    protected void paintComponent(Graphics graphics) {
        graphics.setColor(Color.RED);
        graphics.fillRect(0, 0, getWidth(), getHeight());
    }
}
