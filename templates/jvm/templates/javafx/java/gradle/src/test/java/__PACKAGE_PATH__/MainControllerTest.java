package {{PACKAGE}};

import static org.junit.jupiter.api.Assertions.assertEquals;

import org.junit.jupiter.api.Test;

class MainControllerTest {

    @Test
    void greetsByName() {
        assertEquals("Hello, Ada!", MainController.greeting("  Ada "));
    }

    @Test
    void greetsTheWorldWithoutAName() {
        assertEquals("Hello, world!", MainController.greeting(""));
    }
}
