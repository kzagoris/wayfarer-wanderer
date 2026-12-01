package {{PACKAGE}};

import javafx.application.Application;

/**
 * Starts {@link App}. Launcher does not extend Application, so Java runs it with JavaFX on the plain classpath on any
 * JDK, without asking for JavaFX modules first.
 */
public final class Launcher {

    private Launcher() {
    }

    public static void main(String[] args) {
        Application.launch(App.class, args);
    }
}
