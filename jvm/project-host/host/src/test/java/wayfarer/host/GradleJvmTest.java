package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import org.gradle.util.GradleVersion;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

/** The JVM Gradle runs on during import: one the wrapper's Gradle runs on, where the JDK taken first is too new for it. */
class GradleJvmTest {
    private static final Protocol.Jvm JAVA_17 = new Protocol.Jvm("/opt/jdk-17", "17.0.12", 17, "Eclipse Adoptium");
    private static final Protocol.Jvm JAVA_21 = new Protocol.Jvm("/opt/jdk-21", "21.0.5", 21, "Eclipse Adoptium");
    private static final Protocol.Jvm JAVA_21_NEWER = new Protocol.Jvm("/opt/jdk-21-newer", "21.0.9", 21, "Amazon.com Inc.");
    private static final Protocol.Jvm JAVA_25 = new Protocol.Jvm("/opt/jdk-25", "25.0.1", 25, "Eclipse Adoptium");
    private static final Protocol.Jvm JAVA_27 = new Protocol.Jvm("/opt/jdk-27", "27.0.1", 27, "Arch Linux");

    @Test
    void eachGradleRunsOnTheJavasTheMatrixGivesIt() {
        assertTrue(ImportJvms.runsGradle(11, GradleVersion.version("8.14.3")));
        assertFalse(ImportJvms.runsGradle(11, GradleVersion.version("9.0.0")));
        assertTrue(ImportJvms.runsGradle(21, GradleVersion.version("8.5")));
        assertFalse(ImportJvms.runsGradle(21, GradleVersion.version("8.4")));
        assertFalse(ImportJvms.runsGradle(25, GradleVersion.version("8.14.3")));
        assertTrue(ImportJvms.runsGradle(25, GradleVersion.version("9.1.0")));
        assertFalse(ImportJvms.runsGradle(27, GradleVersion.version("9.4.1")));
        assertTrue(ImportJvms.runsGradle(27, GradleVersion.version("9.9.4")));
        // A release candidate is its release; a Java newer than the matrix is not known to run anything.
        assertTrue(ImportJvms.runsGradle(27, GradleVersion.version("9.8.0-rc-1")));
        assertFalse(ImportJvms.runsGradle(99, GradleVersion.version("9.9.4")));
    }

    @Test
    void aJdkTooNewForTheWrappersGradleGivesWayToTheNewestThatRunsIt() {
        List<Protocol.Jvm> known = List.of(JAVA_27, JAVA_17, JAVA_21, JAVA_21_NEWER, JAVA_25);

        assertSame(JAVA_17, ImportJvms.runningGradle(JAVA_27, GradleVersion.version("8.4"), known));
        assertSame(JAVA_21_NEWER, ImportJvms.runningGradle(JAVA_27, GradleVersion.version("8.5"), known));
        assertSame(JAVA_25, ImportJvms.runningGradle(JAVA_27, GradleVersion.version("9.4.1"), known));
    }

    @Test
    void aJdkThatRunsTheGradleOrAnUnknownGradleKeepsTheJdkTaken() {
        List<Protocol.Jvm> known = List.of(JAVA_27, JAVA_17, JAVA_21, JAVA_25);

        assertSame(JAVA_17, ImportJvms.runningGradle(JAVA_17, GradleVersion.version("8.14.3"), known));
        assertSame(JAVA_27, ImportJvms.runningGradle(JAVA_27, GradleVersion.version("9.9.4"), known));
        assertSame(JAVA_27, ImportJvms.runningGradle(JAVA_27, null, known));
        // None runs it: the JDK taken, whose failure then says why.
        assertSame(JAVA_27, ImportJvms.runningGradle(JAVA_27, GradleVersion.version("8.4"), List.of(JAVA_27, JAVA_25)));
    }

    @Test
    void theWrappersDistributionNamesItsGradle(@TempDir Path root) throws IOException {
        assertNull(GradleEvaluator.wrapperVersion(root));
        Path wrapper = Files.createDirectories(root.resolve("gradle").resolve("wrapper"));
        Path properties = wrapper.resolve("gradle-wrapper.properties");

        Files.writeString(properties, "distributionUrl=https\\://services.gradle.org/distributions/gradle-8.4-bin.zip\n");
        assertEquals(GradleVersion.version("8.4"), GradleEvaluator.wrapperVersion(root));
        Files.writeString(properties, "distributionUrl=https\\://services.gradle.org/distributions/gradle-9.0.0-rc-1-all.zip\n");
        assertEquals(GradleVersion.version("9.0.0-rc-1"), GradleEvaluator.wrapperVersion(root));
        Files.writeString(properties, "distributionUrl=https\\://mirror.example.com/gradle/latest.zip\n");
        assertNull(GradleEvaluator.wrapperVersion(root));
    }
}
