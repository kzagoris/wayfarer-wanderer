package {{PACKAGE}};

import javafx.event.ActionEvent;
import javafx.fxml.FXML;
import javafx.scene.control.Label;
import javafx.scene.control.TextField;

public class MainController {

    @FXML
    private TextField nameField;

    @FXML
    private Label greetingLabel;

    @FXML
    private void initialize() {
        greetingLabel.setText(greeting(""));
    }

    @FXML
    private void onGreet(ActionEvent event) {
        greetingLabel.setText(greeting(nameField.getText()));
    }

    static String greeting(String name) {
        String trimmed = name == null ? "" : name.strip();
        return "Hello, " + (trimmed.isEmpty() ? "world" : trimmed) + "!";
    }
}
