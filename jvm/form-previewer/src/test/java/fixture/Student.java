package fixture;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.file.Files;
import java.nio.file.Path;
import javax.swing.JButton;
import javax.swing.JPanel;

/** A class the test forms are bound to, as a student's is: loading it at all leaves a marker file and fails, so the
 *  previewer's tests know its constructor, createUIComponents() and listeners never ran. */
public class Student {
    static {
        String marker = System.getProperty("wayfarer.studentMarker");
        if (marker != null) {
            try {
                Files.writeString(Path.of(marker), "loaded");
            } catch (IOException error) {
                throw new UncheckedIOException(error);
            }
        }
        if (true) {
            throw new IllegalStateException("The bound class was loaded");
        }
    }

    public JPanel contentPane;
    public JButton special;
    public JPanel custom;

    public Student() {
        special.addActionListener(e -> System.out.println("clicked"));
    }

    private void createUIComponents() {
        special = new JButton("from createUIComponents");
        custom = new JPanel();
    }
}
