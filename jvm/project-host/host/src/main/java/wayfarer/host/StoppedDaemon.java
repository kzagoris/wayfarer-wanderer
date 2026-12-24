package wayfarer.host;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

/**
 * The end of a Gradle daemon that was stopped as its build did not heed a cancel. Gradle answers the cancel first and ends the
 * daemon's process after it, and until then the build's scripts may go on: whoever is told that a build has stopped is to be told
 * once they cannot. A daemon whose build ended by itself is not stopped, and serves the next build.
 */
final class StoppedDaemon {
    /** How long a daemon has to end by itself, and then to be gone once it is killed. Both fit, with the ten seconds Gradle gives
     * a build to heed the cancel, in what the client waits before it ends this host with all it started. */
    private static final long ITSELF_MILLIS = 2_000, KILLED_MILLIS = 1_000;

    private StoppedDaemon() {
    }

    /** Where an init script says what daemon it runs in. */
    static Path saidBy(Path initScript) {
        return Path.of(initScript + ".pid");
    }

    /** What has an init script say it, by its process id: init scripts run before any script of the build does. */
    static String saying(Path initScript) {
        return "// Which daemon is to have ended where the build does not heed a cancel.\n"
                + "if (gradle.parent == null) {\n"
                + "    new File('" + saidBy(initScript).toString().replace("\\", "/").replace("'", "\\'")
                + "').text = java.lang.management.ManagementFactory.runtimeMXBean.name.split('@')[0]\n"
                + "}\n";
    }

    /** Whether a build failed as its daemon was stopped or went away. The classes are the build's own Gradle's, so known by name. */
    static boolean is(Throwable failure) {
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            String name = cause.getClass().getSimpleName();
            if (name.equals("DaemonStoppedException") || name.equals("DaemonDisappearedException")) {
                return true;
            }
        }
        return false;
    }

    /** Waits until the daemon whose process id is in {@code said} has ended, and kills it where it does not. With none there, no
     * script of the build has run. */
    static void awaitEnd(Path said) {
        long id;
        try {
            id = Long.parseLong(Files.readString(said).strip());
        } catch (IOException | NumberFormatException none) {
            return;
        }
        ProcessHandle.of(id).ifPresent(daemon -> {
            if (!ends(daemon, ITSELF_MILLIS)) {
                System.err.println("wayfarer gradle: the stopped daemon " + id + " did not end and is killed");
                daemon.destroyForcibly();
                ends(daemon, KILLED_MILLIS);
            }
        });
    }

    private static boolean ends(ProcessHandle daemon, long millis) {
        try {
            daemon.onExit().get(millis, TimeUnit.MILLISECONDS);
            return true;
        } catch (TimeoutException | ExecutionException goingOn) {
            return !daemon.isAlive();
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
            return !daemon.isAlive();
        }
    }
}
