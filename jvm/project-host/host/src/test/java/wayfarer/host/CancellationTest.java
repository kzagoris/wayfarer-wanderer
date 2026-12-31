package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import org.junit.jupiter.api.Test;

final class CancellationTest {
    @Test
    void aCancelledRequestIsNotAnsweredBeforeWhatItStartedIsKilled() throws InterruptedException {
        Cancellation cancellation = new Cancellation();
        CountDownLatch killing = new CountDownLatch(1);
        CountDownLatch goOn = new CountDownLatch(1);
        AtomicBoolean killed = new AtomicBoolean();
        AtomicBoolean killedFirst = new AtomicBoolean();
        cancellation.onCancel(() -> {
            killing.countDown();
            try {
                goOn.await();
            } catch (InterruptedException ended) {
                return;
            }
            killed.set(true);
        });
        Thread canceller = new Thread(cancellation::cancel);
        canceller.start();
        assertTrue(killing.await(30, TimeUnit.SECONDS));
        assertTrue(cancellation.isCancelled());
        Thread worker = new Thread(() -> {
            cancellation.awaitTold();
            killedFirst.set(killed.get());
        });
        worker.start();
        while (worker.getState() != Thread.State.WAITING && worker.isAlive()) {
            Thread.onSpinWait();
        }
        goOn.countDown();
        worker.join();
        canceller.join();
        assertTrue(killedFirst.get());
        new Cancellation().awaitTold();
    }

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
