package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertSame;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

/**
 * A build that ran on a JDK nothing chose moves to a JDK of the release it compiles for: Maven on Java 27 compiling for 21
 * with a Lombok that knows no 27 builds on a JDK 21.
 */
class ReleaseJdkTest {
    @TempDir
    Path folder;

    private Protocol.Jvm newest;
    private Protocol.Jdk jdk17;
    private Protocol.Jdk jdk21;
    private Protocol.Jdk jdk21Older;

    @BeforeEach
    void jdks() throws IOException {
        newest = Jvms.at(fakeJdk("jdk-27", "27.0.1", "Arch Linux"));
        // Versions no real JDK has, so the JVM running the test, also among the candidates, never wins.
        jdk17 = jdk("temurin-17", fakeJdk("jdk-17", "17.0.99", "Eclipse Adoptium"));
        jdk21 = jdk("temurin-21", fakeJdk("jdk-21", "21.0.99", "Eclipse Adoptium"));
        jdk21Older = jdk("corretto-21", fakeJdk("jdk-21-older", "21.0.98", "Amazon.com Inc."));
    }

    @Test
    void aBuildCompilingForAnOlderReleaseMovesToThatReleasesNewestJdk() {
        Protocol.JvmEnvironment toolchain = new Protocol.JvmEnvironment("/opt/toolchain-25", 25, "Eclipse Adoptium",
                new Protocol.Requirement(null, 25, null, "gradle-toolchain"));
        Protocol.WorkspaceResult result = result(target("app", onNewest(21), new Protocol.SourceSet("app/main", "main", "main", false, null, null, null, null,
                        onNewest(21), null, null, null)), target("core", onNewest(17), null), target("tooled", toolchain, null));

        Protocol.WorkspaceResult moved = ImportJvms.forRelease(result, params(jdk17, jdk21Older, jdk21), release -> true);

        assertEquals(jdk21.home(), moved.importJvm().home());
        for (Protocol.BuildTarget target : moved.targets().subList(0, 2)) {
            assertEquals(jdk21.home(), target.jvmBuildTarget().javaHome());
            assertEquals(jdk21.home(), target.runEnvironment().javaHome());
            assertEquals("Eclipse Adoptium", target.jvmBuildTarget().vendor());
        }
        assertEquals(21, moved.targets().get(0).jvmBuildTarget().javaVersion());
        assertEquals(17, moved.targets().get(1).jvmBuildTarget().javaVersion());
        assertEquals(jdk21.home(), moved.targets().get(0).sourceSets().get(0).jdk().javaHome());
        // So does what each compilation runs on.
        assertEquals(List.of(jdk21.home(), jdk21.home(), toolchain.javaHome()),
                moved.targets().stream().map(target -> target.compilations().get(0).jdk().javaHome()).toList());
        // A module with a toolchain of its own keeps it, and does not count toward the release.
        assertSame(toolchain, moved.targets().get(2).jvmBuildTarget());
    }

    @Test
    void theResultStandsWhereNoJdkOfTheReleaseIsKnownOrTheReleaseIsTooOld() {
        Protocol.WorkspaceResult forTwentyOne = result(target("app", onNewest(21), null));
        assertSame(forTwentyOne, ImportJvms.forRelease(forTwentyOne, params(jdk17), release -> true));
        // The build tool must run on it: Gradle 8.4 does not run on 21.
        assertSame(forTwentyOne, ImportJvms.forRelease(forTwentyOne, params(jdk21), release -> false));

        Protocol.WorkspaceResult forEleven = result(target("old", onNewest(11), null));
        assertSame(forEleven, ImportJvms.forRelease(forEleven, params(jdk17, jdk21), release -> true));

        Protocol.WorkspaceResult forTwentySeven = result(target("new", onNewest(27), null));
        assertSame(forTwentySeven, ImportJvms.forRelease(forTwentySeven, params(jdk17, jdk21), release -> true));
    }

    private Protocol.JvmEnvironment onNewest(int release) {
        return new Protocol.JvmEnvironment(newest.home(), release, newest.vendor(), null);
    }

    private static Protocol.BuildTarget target(String id, Protocol.JvmEnvironment compile, Protocol.SourceSet set) {
        return new Protocol.BuildTarget(id, ":", id + "/pom.xml", id, "/work/" + id, List.of("java"), compile, compile, set == null ? List.of() : List.of(set),
                List.of(), List.of(), List.of(), List.of(), null, List.of(), List.of(new Protocol.Compilation("compileJava", "java", "jvm", false, List.of(), null, null, List.of(), null, null, null, compile, false)));
    }

    private Protocol.WorkspaceResult result(Protocol.BuildTarget... targets) {
        return new Protocol.WorkspaceResult(1, "/work", "maven", "/work/pom.xml", newest, List.of(new Protocol.Build(":", "/work")), List.of(targets), List.of(), null);
    }

    private Protocol.ImportParams params(Protocol.Jdk... table) {
        return new Protocol.ImportParams("/work", 1, null, null, null, null, List.of(table));
    }

    private static Protocol.Jdk jdk(String name, Path home) {
        Protocol.Jvm jvm = Jvms.at(home);
        return new Protocol.Jdk(name, home.toString(), jvm.version(), jvm.feature(), jvm.vendor());
    }

    private Path fakeJdk(String name, String version, String vendor) throws IOException {
        Path home = Files.createDirectories(folder.resolve(name));
        Files.createDirectories(home.resolve("bin"));
        Files.writeString(home.resolve("bin").resolve(MavenEvaluator.isWindows() ? "java.exe" : "java"), "");
        Files.writeString(home.resolve("release"), "JAVA_VERSION=\"" + version + "\"\nIMPLEMENTOR=\"" + vendor + "\"\n");
        return home;
    }
}
