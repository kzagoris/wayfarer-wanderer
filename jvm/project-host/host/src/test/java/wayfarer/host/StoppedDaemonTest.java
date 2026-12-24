package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertDoesNotThrow;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

final class StoppedDaemonTest {
    /** As Gradle names its own, which are not on the host's class path. */
    private static final class DaemonStoppedException extends RuntimeException {
        private static final long serialVersionUID = 1L;
    }

    @Test
    void aStoppedDaemonIsKnownByWhatFailedTheBuildAndABuildThatEndedByItselfIsNotOne() {
        assertTrue(StoppedDaemon.is(new IllegalStateException("cancelled", new RuntimeException(new DaemonStoppedException()))));
        assertFalse(StoppedDaemon.is(new IllegalStateException("cancelled", new RuntimeException("Build cancelled."))));
    }

    @Test
    void oneThatDoesNotEndByItselfIsGoneAfterTheWait(@TempDir Path folder) throws IOException {
        // It runs until its input closes, which it does not here.
        Process going = new ProcessBuilder(Path.of(System.getProperty("java.home"), "bin", "java").toString(), "-cp",
                System.getProperty("java.class.path"), Waiting.class.getName()).start();
        try {
            Path said = Files.writeString(folder.resolve("daemon.pid"), going.pid() + "\n");
            StoppedDaemon.awaitEnd(said);
            assertFalse(going.isAlive());
        } finally {
            going.destroyForcibly();
        }
    }

    @Test
    void whereNoneSaidWhichItIsThereIsNothingToWaitFor(@TempDir Path folder) throws IOException {
        assertDoesNotThrow(() -> StoppedDaemon.awaitEnd(folder.resolve("none.pid")));
        Path half = Files.writeString(folder.resolve("half.pid"), "");
        assertDoesNotThrow(() -> StoppedDaemon.awaitEnd(half));
    }

    static final class Waiting {
        public static void main(String[] arguments) throws IOException {
            while (System.in.read() >= 0) {
                // Until it is closed.
            }
        }
    }
}
