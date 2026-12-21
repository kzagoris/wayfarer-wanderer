package wayfarer.host;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Properties;
import java.util.Set;
import java.util.function.IntPredicate;
import org.gradle.util.GradleVersion;

/** The JDK a build tool runs on during import, recorded as the snapshot's import toolchain. */
final class ImportJvms {
    private ImportJvms() {
    }

    /** Maven runs on the JDK the workspace records, else JAVA_HOME, else the host's own JVM. */
    static Protocol.Jvm forMaven(Protocol.ImportParams params) {
        Protocol.Jvm recorded = usable(params.jdk());
        if (recorded != null) {
            return recorded;
        }
        Protocol.Jvm environment = usable(System.getenv("JAVA_HOME"));
        return environment != null ? environment : Jvms.current();
    }

    /** The oldest release whose JDK a build compiling for it is moved to ({@link #forRelease}). */
    static final int LEAST_MATCHED_RELEASE = 17;

    /**
     * Whether nothing chose the JDK the build tool ran on, so it took the host's own JVM: no JDK the workspace records, no
     * JAVA_HOME and, for Gradle, no gradle-daemon-jvm.properties version or org.gradle.java.home.
     */
    static boolean nothingChose(Path root, Protocol.ImportParams params, boolean gradle) {
        if (usable(params.jdk()) != null || usable(System.getenv("JAVA_HOME")) != null) {
            return false;
        }
        if (!gradle) {
            return true;
        }
        String wanted = GradleEvaluator.properties(root.resolve("gradle").resolve("gradle-daemon-jvm.properties")).getProperty("toolchainVersion");
        return (wanted == null || wanted.isBlank())
                && GradleEvaluator.properties(root.resolve("gradle.properties")).getProperty("org.gradle.java.home") == null;
    }

    /**
     * The result with its build tool moved to a JDK of the release its modules compile for, where it ran on a newer JDK
     * that nothing chose: Maven or Gradle on Java 27 compiles for 21 with an annotation processor (Lombok) that knows no 27,
     * while the build passes on a JDK 21. The release is the newest the modules that compile on the build tool's own JDK ask
     * for, from {@value #LEAST_MATCHED_RELEASE} on, as an older one's JDK may be too old for the build's plugins; its newest
     * JDK known that {@code runs} the build tool is taken, and where there is none the result stands. Each module, run and
     * source set that took the old JDK takes the new one, so the editor reads the release's own JDK as well.
     */
    static Protocol.WorkspaceResult forRelease(Protocol.WorkspaceResult result, Protocol.ImportParams params, IntPredicate runs) {
        Protocol.Jvm old = result.importJvm();
        if (old == null || old.feature() == null) {
            return result;
        }
        int release = 0;
        for (Protocol.BuildTarget target : result.targets()) {
            Protocol.JvmEnvironment compile = target.jvmBuildTarget();
            if (compile != null && compile.required() == null && compile.javaVersion() != null && samePath(compile.javaHome(), old.home())) {
                release = Math.max(release, compile.javaVersion());
            }
        }
        if (release < LEAST_MATCHED_RELEASE || release >= old.feature() || !runs.test(release)) {
            return result;
        }
        Protocol.Jvm best = null;
        for (Protocol.Jvm candidate : candidates(params)) {
            if (candidate.feature() != null && candidate.feature() == release
                    && (best == null || compareVersions(candidate.version(), best.version()) > 0)) {
                best = candidate;
            }
        }
        if (best == null) {
            return result;
        }
        System.err.println("wayfarer import: the build compiles for Java " + release + ", so it runs on " + best.home()
                + " rather than " + old.home() + " (Java " + old.feature() + ")");
        List<Protocol.BuildTarget> targets = new ArrayList<>();
        for (Protocol.BuildTarget t : result.targets()) {
            List<Protocol.SourceSet> sets = null;
            if (t.sourceSets() != null) {
                sets = new ArrayList<>();
                for (Protocol.SourceSet s : t.sourceSets()) {
                    sets.add(new Protocol.SourceSet(s.id(), s.key(), s.name(), s.test(), s.sources(), s.outputs(), s.dependencyModules(), s.compiler(),
                            moved(s.jdk(), old, best), s.languages(), s.generators()));
                }
            }
            targets.add(new Protocol.BuildTarget(t.id(), t.build(), t.path(), t.displayName(), t.baseDirectory(), t.languageIds(), moved(t.jvmBuildTarget(), old, best),
                    moved(t.runEnvironment(), old, best), sets, t.tasks(), t.mainClasses(), t.activeProfiles(), t.absentLibraries(), t.problem(),
                    t.siblings()));
        }
        return new Protocol.WorkspaceResult(result.generation(), result.root(), result.buildSystem(), result.buildFile(), best, result.builds(), targets,
                result.buildInputs(), result.outputRoot());
    }

    /** An environment on {@code from}'s home put on {@code to}'s; any other as it is. */
    private static Protocol.JvmEnvironment moved(Protocol.JvmEnvironment environment, Protocol.Jvm from, Protocol.Jvm to) {
        if (environment == null || !samePath(environment.javaHome(), from.home())) {
            return environment;
        }
        return new Protocol.JvmEnvironment(to.home(), environment.javaVersion(), environment.vendor() == null ? null : to.vendor(),
                environment.required());
    }

    private static boolean samePath(String a, String b) {
        return a != null && b != null && Path.of(a).toAbsolutePath().normalize().equals(Path.of(b).toAbsolutePath().normalize());
    }

    /**
     * The JVM the Gradle daemon runs on: the version gradle/gradle-daemon-jvm.properties asks for; else none, where
     * gradle.properties names org.gradle.java.home (Gradle honours it itself); else the JDK the workspace records, else
     * JAVA_HOME, as the wrapper on the command line would take it; else the host's own JVM. One of those that the wrapper's
     * Gradle does not run on gives way to the newest JDK known that it does ({@link #runningGradle}).
     */
    static Protocol.Jvm forGradle(Path root, Protocol.ImportParams params) {
        Properties criteria = GradleEvaluator.properties(root.resolve("gradle").resolve("gradle-daemon-jvm.properties"));
        String wanted = criteria.getProperty("toolchainVersion");
        if (wanted != null && !wanted.isBlank()) {
            int feature = Jvms.feature(wanted.strip());
            List<Protocol.Jdk> table = new ArrayList<>();
            for (Protocol.Jvm candidate : candidates(params)) {
                if (candidate.feature() != null) {
                    table.add(new Protocol.Jdk(candidate.home(), candidate.home(), candidate.version(), candidate.feature(), candidate.vendor()));
                }
            }
            Protocol.Requirement required = new Protocol.Requirement(null, feature, criteria.getProperty("toolchainVendor"), "gradle-daemon");
            Protocol.Jdk chosen = choose(required, table);
            if (chosen != null) {
                return usable(chosen.home());
            }
            throw new Problems.Problem("gradle/gradle-daemon-jvm.properties asks for Java " + feature
                    + " to run Gradle, and no JDK " + feature + " was found. Install one, or record it as the project's JDK.",
                    new Protocol.Failure(Protocol.MISSING_JDK, required));
        }
        if (GradleEvaluator.properties(root.resolve("gradle.properties")).getProperty("org.gradle.java.home") != null) {
            return null;
        }
        Protocol.Jvm recorded = usable(params.jdk());
        Protocol.Jvm environment = usable(System.getenv("JAVA_HOME"));
        Protocol.Jvm taken = recorded != null ? recorded : environment != null ? environment : Jvms.current();
        return runningGradle(taken, GradleEvaluator.wrapperVersion(root), candidates(params));
    }

    /**
     * Each Java release from 17 and the first Gradle that runs on it, as Gradle's compatibility matrix has it
     * (docs.gradle.org/current/userguide/compatibility.html). Java 8 to 16 run every Gradle 8 and no Gradle 9. Held apart,
     * so a Maven or IntelliJ import never loads Gradle's classes.
     */
    private static final class GradleJavas {
        private GradleJavas() {
        }

        static final Map<Integer, GradleVersion> FIRST_GRADLE = Map.ofEntries(
                Map.entry(17, GradleVersion.version("7.3")), Map.entry(18, GradleVersion.version("7.5")),
                Map.entry(19, GradleVersion.version("7.6")), Map.entry(20, GradleVersion.version("8.3")),
                Map.entry(21, GradleVersion.version("8.5")), Map.entry(22, GradleVersion.version("8.8")),
                Map.entry(23, GradleVersion.version("8.10")), Map.entry(24, GradleVersion.version("8.14")),
                Map.entry(25, GradleVersion.version("9.1.0")), Map.entry(26, GradleVersion.version("9.4.0")),
                Map.entry(27, GradleVersion.version("9.8.0")));

        static final GradleVersion GRADLE_9 = GradleVersion.version("9.0");
    }

    /** Whether Gradle {@code gradle} is known to run on Java {@code feature}; a Java newer than the matrix is not known to. */
    static boolean runsGradle(int feature, GradleVersion gradle) {
        GradleVersion base = gradle.getBaseVersion();
        if (feature >= 8 && feature < 17) {
            return base.compareTo(GradleJavas.GRADLE_9) < 0;
        }
        GradleVersion first = GradleJavas.FIRST_GRADLE.get(feature);
        return first != null && base.compareTo(first) >= 0;
    }

    /**
     * The JVM to run Gradle {@code gradle} on: {@code taken} where it runs it, else the newest of {@code candidates} that
     * does (Gradle 8.4 on JDK 21 where JAVA_HOME is 27, as IntelliJ picks a Gradle JVM), else {@code taken} all the same.
     * A Gradle whose version is not known keeps {@code taken}.
     */
    static Protocol.Jvm runningGradle(Protocol.Jvm taken, GradleVersion gradle, List<Protocol.Jvm> candidates) {
        if (gradle == null || taken.feature() == null || runsGradle(taken.feature(), gradle)) {
            return taken;
        }
        Protocol.Jvm best = null;
        for (Protocol.Jvm candidate : candidates) {
            if (candidate.feature() != null && runsGradle(candidate.feature(), gradle) && (best == null
                    || candidate.feature() > best.feature()
                    || candidate.feature().equals(best.feature()) && compareVersions(candidate.version(), best.version()) > 0)) {
                best = candidate;
            }
        }
        if (best == null) {
            return taken;
        }
        System.err.println("wayfarer gradle: Gradle " + gradle.getVersion() + " does not run on Java " + taken.feature()
                + " (" + taken.home() + "), so it runs on Java " + best.feature() + " (" + best.home() + ")");
        return best;
    }

    /** A JDK home that has a java to run and a release file that says its version; null otherwise. */
    static Protocol.Jvm usable(String home) {
        if (home == null || home.isBlank()) {
            return null;
        }
        Path path = Path.of(home).toAbsolutePath().normalize();
        String java = MavenEvaluator.isWindows() ? "java.exe" : "java";
        if (!Files.isRegularFile(path.resolve("bin").resolve(java))) {
            return null;
        }
        Protocol.Jvm jvm = Jvms.at(path);
        return jvm.version() == null ? null : jvm;
    }

    /**
     * The JDKs the workspace and environment name, the host's own, then those the IDE's table holds. The host never
     * searches the disk for JDKs: the IDE sends its table with each import.
     */
    static List<Protocol.Jvm> candidates(Protocol.ImportParams params) {
        List<Protocol.Jvm> found = new ArrayList<>();
        add(found, usable(params.jdk()));
        add(found, usable(System.getenv("JAVA_HOME")));
        add(found, usable(System.getProperty("java.home")));
        if (params.jdks() != null) {
            for (Protocol.Jdk jdk : params.jdks()) {
                add(found, usable(jdk.home()));
            }
        }
        return found;
    }

    /** The home of the JDK the IDE's table holds under {@code name} (IntelliJ's names included), while it is usable. */
    static String named(String name, List<Protocol.Jdk> jdks) {
        if (name == null || name.isBlank() || jdks == null) {
            return null;
        }
        for (Protocol.Jdk jdk : jdks) {
            if (name.equalsIgnoreCase(jdk.name()) && usable(jdk.home()) != null) {
                return usable(jdk.home()).home();
            }
        }
        return null;
    }

    /**
     * The JDK a requirement picks from the table: the exact name (any case), else the same feature and distribution, else
     * the same feature from any vendor; the newest update first and table order on a tie; null for none. The app follows
     * the same order (JdkResolution.Choose), and both test suites read the cases in protocol/jdk-resolution.json.
     */
    static Protocol.Jdk choose(Protocol.Requirement requirement, List<Protocol.Jdk> jdks) {
        if (requirement == null || jdks == null) {
            return null;
        }
        if (requirement.name() != null && !requirement.name().isBlank()) {
            for (Protocol.Jdk jdk : jdks) {
                if (requirement.name().equalsIgnoreCase(jdk.name())) {
                    return jdk;
                }
            }
        }
        if (requirement.feature() == null) {
            return null;
        }
        List<Protocol.Jdk> sameFeature = new ArrayList<>();
        for (Protocol.Jdk jdk : jdks) {
            if (requirement.feature().equals(jdk.feature())) {
                sameFeature.add(jdk);
            }
        }
        if (requirement.vendor() != null && !requirement.vendor().isBlank()) {
            String wanted = distribution(requirement.vendor());
            List<Protocol.Jdk> ofVendor = new ArrayList<>();
            for (Protocol.Jdk jdk : sameFeature) {
                if (wanted.equals(distribution(jdk.vendor()))) {
                    ofVendor.add(jdk);
                }
            }
            Protocol.Jdk newest = newest(ofVendor);
            if (newest != null) {
                return newest;
            }
        }
        return newest(sameFeature);
    }

    /**
     * The JDK a module ends up with. Its own requirement (the build's declaration) takes a home from the table when the
     * build found none itself; without one, the project's requirement is the module's, and a project requirement no JDK
     * meets leaves the module without a home. A null home with a requirement is what the app shows as a missing JDK.
     */
    static Protocol.JvmEnvironment settle(Protocol.JvmEnvironment environment, Protocol.ImportParams params) {
        if (environment == null) {
            return null;
        }
        if (environment.required() != null) {
            if (environment.javaHome() != null) {
                return environment;
            }
            Protocol.Jdk chosen = choose(environment.required(), usableJdks(params));
            if (chosen == null) {
                return environment;
            }
            String vendor = environment.vendor() != null ? environment.vendor() : chosen.vendor();
            return new Protocol.JvmEnvironment(usable(chosen.home()).home(), environment.javaVersion(), vendor, environment.required());
        }
        if (params.jdkRequired() == null) {
            return environment;
        }
        String home = usable(params.jdk()) != null ? environment.javaHome() : null;
        return new Protocol.JvmEnvironment(home, environment.javaVersion(), home == null ? null : environment.vendor(), params.jdkRequired());
    }

    /** Every module of {@code result} settled against the table its import was sent ({@link #settle}). */
    static Protocol.WorkspaceResult settle(Protocol.WorkspaceResult result, Protocol.ImportParams params) {
        List<Protocol.BuildTarget> targets = new ArrayList<>();
        for (Protocol.BuildTarget t : result.targets()) {
            targets.add(new Protocol.BuildTarget(t.id(), t.build(), t.path(), t.displayName(), t.baseDirectory(), t.languageIds(),
                    settle(t.jvmBuildTarget(), params), settle(t.runEnvironment(), params), settleSets(t.sourceSets(), params), t.tasks(),
                    t.mainClasses(), t.activeProfiles(), t.absentLibraries(), t.problem(), t.siblings()));
        }
        return new Protocol.WorkspaceResult(result.generation(), result.root(), result.buildSystem(), result.buildFile(),
                result.importJvm(), result.builds(), targets, result.buildInputs(), result.outputRoot());
    }

    /** Each set whose compile asks for a JDK the build tool did not find given one of the table, where one meets it. */
    private static List<Protocol.SourceSet> settleSets(List<Protocol.SourceSet> sets, Protocol.ImportParams params) {
        if (sets == null) {
            return null;
        }
        List<Protocol.SourceSet> settled = new ArrayList<>();
        for (Protocol.SourceSet s : sets) {
            settled.add(s.jdk() == null || s.jdk().required() == null ? s : new Protocol.SourceSet(s.id(), s.key(), s.name(), s.test(), s.sources(),
                    s.outputs(), s.dependencyModules(), s.compiler(), settle(s.jdk(), params), s.languages(), s.generators()));
        }
        return settled;
    }

    /** The table's JDKs whose homes still hold a JDK. */
    static List<Protocol.Jdk> usableJdks(Protocol.ImportParams params) {
        List<Protocol.Jdk> found = new ArrayList<>();
        if (params.jdks() != null) {
            for (Protocol.Jdk jdk : params.jdks()) {
                if (usable(jdk.home()) != null) {
                    found.add(jdk);
                }
            }
        }
        return found;
    }

    private static final Set<String> DISTRIBUTIONS = Set.of("temurin", "adopt", "corretto", "zulu", "liberica", "ms", "jbr",
            "graalvm", "semeru", "sapmachine", "dragonwell", "kona", "openjdk", "jdk");

    /** The short name of a distribution from the IMPLEMENTOR a release file names, as the app's JdkRegistry.Distribution. */
    static String distribution(String vendor) {
        String v = vendor == null ? "" : vendor.strip().toLowerCase(Locale.ROOT);
        if (DISTRIBUTIONS.contains(v)) {
            return v;
        }
        if (v.contains("adoptium") || v.contains("temurin")) {
            return "temurin";
        }
        if (v.contains("adoptopenjdk")) {
            return "adopt";
        }
        if (v.contains("amazon")) {
            return "corretto";
        }
        if (v.contains("azul")) {
            return "zulu";
        }
        if (v.contains("bellsoft")) {
            return "liberica";
        }
        if (v.contains("microsoft")) {
            return "ms";
        }
        if (v.contains("jetbrains")) {
            return "jbr";
        }
        if (v.contains("graalvm")) {
            return "graalvm";
        }
        if (v.contains("international business machines") || v.startsWith("ibm")) {
            return "semeru";
        }
        if (v.contains("sap")) {
            return "sapmachine";
        }
        if (v.contains("alibaba")) {
            return "dragonwell";
        }
        if (v.contains("tencent")) {
            return "kona";
        }
        if (v.contains("oracle")) {
            return "openjdk";
        }
        return "jdk";
    }

    /** Compares version strings by their numbers in order: 21.0.13 after 21.0.5, 11 before 11.0.25. */
    static int compareVersions(String left, String right) {
        List<Long> a = numbers(left);
        List<Long> b = numbers(right);
        for (int i = 0; i < Math.max(a.size(), b.size()); i++) {
            long x = i < a.size() ? a.get(i) : -1;
            long y = i < b.size() ? b.get(i) : -1;
            if (x != y) {
                return Long.compare(x, y);
            }
        }
        return 0;
    }

    private static Protocol.Jdk newest(List<Protocol.Jdk> jdks) {
        Protocol.Jdk best = null;
        for (Protocol.Jdk jdk : jdks) {
            if (best == null || compareVersions(jdk.version(), best.version()) > 0) {
                best = jdk;
            }
        }
        return best;
    }

    private static List<Long> numbers(String version) {
        List<Long> numbers = new ArrayList<>();
        Long current = null;
        for (char c : (version == null ? "" : version).toCharArray()) {
            if (c >= '0' && c <= '9') {
                current = Math.min((current == null ? 0 : current) * 10 + (c - '0'), Long.MAX_VALUE / 10);
            } else if (current != null) {
                numbers.add(current);
                current = null;
            }
        }
        if (current != null) {
            numbers.add(current);
        }
        return numbers;
    }

    private static void add(List<Protocol.Jvm> found, Protocol.Jvm jvm) {
        if (jvm != null && found.stream().noneMatch(known -> known.home().equalsIgnoreCase(jvm.home()))) {
            found.add(jvm);
        }
    }
}
