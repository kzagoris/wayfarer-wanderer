package fixture;

import java.awt.Graphics;
import javax.swing.JPanel;

/** Base panel whose paintComponent throws, inherited by ChildExploding. */
public class BaseExploding extends JPanel {
    private static final long serialVersionUID = 1L;
    @Override
    protected void paintComponent(Graphics g) {
        super.paintComponent(g);
        throw new IllegalStateException("inherited paint boom");
    }
}
