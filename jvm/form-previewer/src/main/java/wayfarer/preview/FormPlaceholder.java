package wayfarer.preview;

import java.awt.BasicStroke;
import java.awt.Color;
import java.awt.Dimension;
import java.awt.Font;
import java.awt.FontMetrics;
import java.awt.Graphics;
import java.awt.Graphics2D;
import java.awt.RenderingHints;
import javax.swing.JPanel;
import javax.swing.plaf.UIResource;

/**
 * What a component the preview cannot create is drawn as: a class that is not on the module's classpath yet (not built,
 * or misspelt), a form a {@code <nested-form>} names that is not found, or a component whose own code failed. A dashed
 * box with the class's simple name, the size of a button when nothing sets its size. It is a panel, so a container's
 * children are still laid out in it. The previewer makes a subclass of it per label (its stand-in classes), so the
 * forms compiler creates it with no arguments.
 */
public class FormPlaceholder extends JPanel {
    private static final long serialVersionUID = 1L;
    private static final Color LINE = new Color(0x8A, 0x8A, 0x8A);
    private static final Color TEXT = new Color(0x55, 0x55, 0x55);
    private static final Color FILL = new Color(0xF4, 0xF4, 0xF4);

    private final String label;

    public FormPlaceholder(String label) {
        this.label = label == null ? "" : label;
    }

    public String label() {
        return label;
    }

    @Override
    public Dimension getPreferredSize() {
        if (isPreferredSizeSet() || getComponentCount() > 0) {
            return super.getPreferredSize();
        }
        FontMetrics metrics = getFontMetrics(labelFont());
        return new Dimension(Math.max(48, metrics.stringWidth(label) + 16), Math.max(24, metrics.getHeight() + 8));
    }

    @Override
    public Dimension getMinimumSize() {
        if (isMinimumSizeSet() || getComponentCount() > 0) {
            return super.getMinimumSize();
        }
        return new Dimension(24, 16);
    }

    @Override
    protected void paintComponent(Graphics graphics) {
        super.paintComponent(graphics);
        Graphics2D g = (Graphics2D) graphics.create();
        try {
            g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
            g.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON);
            int width = getWidth();
            int height = getHeight();
            if (isOpaque() && (getBackground() == null || getBackground() instanceof UIResource)) {
                g.setColor(FILL);
                g.fillRect(0, 0, width, height);
            }
            g.setColor(LINE);
            g.setStroke(new BasicStroke(1, BasicStroke.CAP_BUTT, BasicStroke.JOIN_MITER, 10, new float[] {4, 3}, 0));
            g.drawRect(0, 0, Math.max(0, width - 1), Math.max(0, height - 1));
            g.setFont(labelFont());
            FontMetrics metrics = g.getFontMetrics();
            int textWidth = metrics.stringWidth(label);
            // Centred in an empty box; in the top left corner of one with children, out of their way.
            int x = getComponentCount() > 0 ? 4 : Math.max(4, (width - textWidth) / 2);
            int y = getComponentCount() > 0 ? metrics.getAscent() + 2 : (height - metrics.getHeight()) / 2 + metrics.getAscent();
            g.setColor(TEXT);
            g.clipRect(1, 1, Math.max(0, width - 2), Math.max(0, height - 2));
            g.drawString(label, x, y);
        } finally {
            g.dispose();
        }
    }

    private Font labelFont() {
        Font font = getFont();
        return font == null ? new Font(Font.DIALOG, Font.PLAIN, 12) : font.deriveFont(Font.ITALIC);
    }
}
