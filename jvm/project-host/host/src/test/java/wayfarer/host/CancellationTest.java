package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;
import org.junit.jupiter.api.Test;

final class CancellationTest {
    @Test
    void whatEndsByItsOwnTokenIsNotInterruptedAndWhatDoesNotIs() {
        Cancellation cancellation = new Cancellation();
        List<String> told = new ArrayList<>();
        cancellation.onCancel(() -> told.add("token"));
        cancellation.bind(Thread.currentThread());
        assertEquals("built", cancellation.outwait(() -> {
            cancellation.cancel();
            assertFalse(Thread.currentThread().isInterrupted());
            return "built";
        }));
        assertEquals(List.of("token"), told);
        assertThrows(Cancellation.Cancelled.class, () -> cancellation.outwait(() -> told.add("a build after the cancel")));
        assertEquals(1, told.size());

        Cancellation other = new Cancellation();
        other.bind(Thread.currentThread());
        other.outwait(() -> "over");
        other.cancel();
        assertTrue(Thread.interrupted());
    }
}
