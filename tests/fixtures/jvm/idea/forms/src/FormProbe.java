import java.awt.event.MouseEvent;
import java.awt.event.MouseListener;
import java.lang.reflect.Field;
import javax.swing.JButton;
import javax.swing.JPanel;
import javax.swing.JTextField;

/** Makes L11's form headless, clicks Run Me as the window would, and says what its fields hold. */
public class FormProbe {
    public static void main(String[] args) throws Exception {
        Main main = new Main();
        JPanel panel1 = (JPanel) field(main, "panel1");
        JTextField results = (JTextField) field(main, "results");
        JButton runMe = (JButton) field(main, "runMe");
        for (MouseListener listener : runMe.getMouseListeners()) {
            listener.mouseClicked(new MouseEvent(runMe, MouseEvent.MOUSE_CLICKED, 0, 0, 1, 1, 1, false));
        }
        System.out.println("panel1 " + panel1.getLayout().getClass().getName());
        System.out.println("runMe " + runMe.getText());
        System.out.println("results " + results.getText());
    }

    private static Object field(Object target, String name) throws ReflectiveOperationException {
        Field field = target.getClass().getDeclaredField(name);
        field.setAccessible(true);
        return field.get(target);
    }
}
