package wayfarer.host;

import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Properties;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.function.IntPredicate;
import java.util.function.UnaryOperator;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Stream;
import org.gradle.tooling.BuildActionExecuter;
import org.gradle.tooling.CancellationTokenSource;
import org.gradle.tooling.GradleConnectionException;
import org.gradle.tooling.GradleConnector;
import org.gradle.tooling.ModelBuilder;
import org.gradle.tooling.ProjectConnection;
import org.gradle.tooling.internal.consumer.DefaultGradleConnector;
import org.gradle.tooling.model.build.BuildEnvironment;
import org.gradle.util.GradleVersion;
import wayfarer.gradle.Redaction;
import wayfarer.gradle.WorkspaceAction;

/**
 * Evaluates a Gradle workspace through the Tooling API, on the Gradle its wrapper selects: an init script applies
 * Wayfarer's model plugin to each build, whose builder returns exactly Wayfarer's model per project (never the
 * built-in Eclipse or IDEA models), and one build action collects every project of the build and of the builds it
 * includes. A project whose script fails is left unconfigured and the rest asked for again, its failure its own problem:
 * Gradle configures a build whole or not at all (BuildController.fetch gives no model of the others either, as of 9.7).
 * Connections stay open per workspace so a reimport finds the daemon warm.
 */
final class GradleEvaluator {
    private static final String UNCONFIGURED = "wayfarer.unconfigured";
    /** The Android variant asked for, as the model's builder reads it (AndroidVariants.REQUESTED). */
    private static final String VARIANT = "wayfarer.android.variant";
    /** Why what is asked for is no variant's name (AndroidVariants.UNREAD). */
    private static final String NO_VARIANT = "wayfarer.android.variant.unread";
    private static final Pattern VARIANT_NAME = Pattern.compile("[A-Za-z][A-Za-z0-9_]{0,199}");
    static final GradleVersion MINIMUM = GradleVersion.version("8.0");

    private final Map<Path, ProjectConnection> connections = new ConcurrentHashMap<>();
    /** The init script of each workspace that no evaluation has now. Each says what daemon it runs in, so one evaluation has it at a time: a cancelled one that goes on beside the next would
     * else take the next one's daemon for its own, and end it. */
    private final Map<Path, Path> initScripts = new HashMap<>();

    /** The most projects that may fail before the build does: each is another evaluation. */
    private static final int MOST_FAILED = 10;
    /** Where this host's Gradle keeps its daemons apart from the user's (PrivateDaemons names it); null for the user's. */
    private static final Path DAEMONS = daemons();
    private static final Pattern FAILED_PROJECT = Pattern.compile("(?:configuring|evaluating) project '(:[^']+)'");

    Protocol.WorkspaceResult evaluate(Path root, Protocol.ImportParams params, Host.Context context) {
        // A wrapper that names a Gradle too old is refused before its distribution is fetched.
        GradleVersion named = wrapperVersion(root);
        if (named != null) {
            refuseOld(named);
        }
        Protocol.Jvm daemonJvm = ImportJvms.forGradle(root, params);
        ProjectConnection connection = connections.computeIfAbsent(root, folder -> connect(folder, params));
        CancellationTokenSource cancel = GradleConnector.newCancellationTokenSource();
        context.cancellation().onCancel(cancel::cancel);
        ImportReports reports = new ImportReports(context);
        OutputStream output = reports.output();
        Path script = null;
        try {
            // The wrapper fetches its Gradle here when it has none yet: the download is told as any other.
            reports.step("Starting Gradle");
            ModelBuilder<BuildEnvironment> asked = connection.model(BuildEnvironment.class)
                    .setJavaHome(daemonJvm == null ? null : Path.of(daemonJvm.home()).toFile())
                    .withCancellationToken(cancel.token())
                    .setStandardOutput(output)
                    .setStandardError(output);
            reports.listenTo(asked);
            BuildEnvironment environment = context.cancellation().outwait(asked::get);
            GradleVersion version = GradleVersion.version(environment.getGradle().getGradleVersion());
            refuseOld(version);
            Protocol.Jvm importJvm = Jvms.at(environment.getJava().getJavaHome().toPath());
            script = takeInitScript(root);
            Path daemon = StoppedDaemon.saidBy(script);
            List<String> arguments = new ArrayList<>(List.of("--init-script", script.toString()));
            if (DAEMONS != null) {
                arguments.add("-Dkotlin.daemon.options=runFilesPath=" + DAEMONS.resolve("kotlin"));
                if (!Files.isDirectory(DAEMONS.resolve(version.getVersion()))) {
                    System.err.println("Gradle " + version.getVersion() + " does not keep its daemons in " + DAEMONS
                            + ", so they are left to end by themselves");
                }
            }
            // What is no variant's name goes nowhere from here, not into the reason either.
            String variant = params.androidVariant() != null && params.androidVariantProblem() == null && VARIANT_NAME.matcher(params.androidVariant()).matches()
                    ? params.androidVariant() : null;
            String noVariant = params.androidVariantProblem() != null ? Redaction.message(params.androidVariantProblem())
                    : variant == null && params.androidVariant() != null ? "what is asked for is no variant's name" : null;
            if (noVariant != null) {
                arguments.add("-D" + NO_VARIANT + "=" + noVariant);
            } else if (variant != null) {
                arguments.add("-D" + VARIANT + "=" + variant);
            }
            // The IDE's JDKs, so a toolchain resolves to one Gradle's own detection would miss.
            Map<String, String> jdkPaths = GradleJdks.environment(root, params.jdks());
            reports.step("Evaluating the build with Gradle " + version.getVersion());
            List<String> models = null;
            Map<String, GradleConnectionException> failed = new LinkedHashMap<>();
            while (models == null) {
                List<String> said = new ArrayList<>(arguments);
                if (!failed.isEmpty()) {
                    said.add("-D" + UNCONFIGURED + "=" + String.join(",", failed.keySet()));
                }
                BuildActionExecuter<List<String>> action = connection.action(new WorkspaceAction())
                        .withArguments(said)
                        .withCancellationToken(cancel.token())
                        .setStandardOutput(output)
                        .setStandardError(output);
                if (jdkPaths != null) {
                    action.setEnvironmentVariables(jdkPaths);
                }
                if (daemonJvm != null) {
                    action.setJavaHome(Path.of(daemonJvm.home()).toFile());
                }
                reports.listenTo(action);
                try {
                    models = context.cancellation().outwait(action::run);
                } catch (GradleConnectionException failure) {
                    if (context.cancellation().isCancelled() && StoppedDaemon.is(failure)) {
                        StoppedDaemon.awaitEnd(daemon);
                    }
                    context.cancellation().throwIfCancelled();
                    String project = failure.getClass().getSimpleName().contains("Cancel") ? null : failedProject(failure);
                    if (project == null || failed.containsKey(project) || failed.size() == MOST_FAILED) {
                        // What failed first is what is wrong: later failures may come of the projects left out.
                        throw failed.isEmpty() ? failure : failed.values().iterator().next();
                    }
                    failed.put(project, failure);
                    reports.step("Evaluating the build without " + String.join(", ", failed.keySet()));
                } finally {
                    // The next build may have another daemon, and may say none.
                    deleteQuietly(daemon);
                }
            }
            List<Protocol.BuildTarget> targets = new ArrayList<>();
            Map<String, String> builds = new LinkedHashMap<>();
            Set<List<String>> known = new HashSet<>();
            Set<String> inputs = new LinkedHashSet<>(rootInputs(root)), platformInputs = new LinkedHashSet<>();
            for (String json : models) {
                context.cancellation().throwIfCancelled();
                JsonObject model = Host.JSON.fromJson(json, JsonObject.class);
                JsonElement buildFiles = model.remove("buildFiles");
                if (buildFiles instanceof JsonArray files) {
                    files.forEach(file -> inputs.add(file.getAsString()));
                }
                JsonElement platformFiles = model.remove("platformFiles");
                if (platformFiles instanceof JsonArray files) {
                    files.forEach(file -> platformInputs.add(file.getAsString()));
                }
                String buildRoot = model.remove("buildRoot").getAsString();
                Protocol.BuildTarget target = withImportHome(Host.JSON.fromJson(model, Protocol.BuildTarget.class), importJvm);
                String build = builds.computeIfAbsent(target.build(), path -> real(buildRoot));
                if (!known.add(List.of(build, target.path()))) {
                    // A build Gradle has twice, its folder reached by a link too: its projects are there already.
                    continue;
                }
                GradleConnectionException failure = Protocol.ROOT_BUILD.equals(target.build()) ? failed.get(target.path()) : null;
                if (failure != null) {
                    target = unconfigured(target, failure);
                    for (String name : List.of("build.gradle", "build.gradle.kts")) {
                        inputs.add(Path.of(target.baseDirectory(), name).toString());
                    }
                }
                target = MainScan.withDiscovered(target);
                targets.add(target);
                context.partial(new Protocol.TargetEvaluated(target));
            }
            targets = withoutSharedSelectors(targets);
            if (targets.stream().anyMatch(target -> target.platforms() != null && target.platforms().android() != null)) {
                // Which variant is read is asked for there.
                platformInputs.add(root.resolve(".wayfarer/project.json").toString());
            }
            List<Protocol.BuildInput> stamped = new ArrayList<>(BuildInputs.stamp(inputs));
            Set<String> plain = new HashSet<>();
            stamped.forEach(input -> plain.add(input.path()));
            BuildInputs.stamp(platformInputs).stream().filter(input -> !plain.contains(input.path()))
                    .forEach(input -> stamped.add(new Protocol.BuildInput(input.path(), input.modified(), input.length(), true)));
            String settings = Files.isRegularFile(root.resolve("settings.gradle.kts")) ? root.resolve("settings.gradle.kts").toString()
                    : Files.isRegularFile(root.resolve("settings.gradle")) ? root.resolve("settings.gradle").toString()
                    : Files.isRegularFile(root.resolve("build.gradle.kts")) ? root.resolve("build.gradle.kts").toString()
                    : root.resolve("build.gradle").toString();
            return new Protocol.WorkspaceResult(params.generation(), root.toString(), "gradle", settings, importJvm,
                    builds.entrySet().stream().map(build -> new Protocol.Build(build.getKey(), build.getValue())).toList(), targets,
                    stamped, null, variant);
        } catch (GradleConnectionException | IllegalStateException failure) {
            context.cancellation().throwIfCancelled();
            if (failure.getClass().getSimpleName().contains("Cancel")) {
                throw new Cancellation.Cancelled();
            }
            // A broken connection is not kept for the next import.
            connections.remove(root);
            closeQuietly(connection);
            Protocol.Requirement jdk = missingJdk(failure);
            throw jdk == null ? new Problems.Problem(say(root, failure), failure)
                    : new Problems.Problem(say(root, failure), new Protocol.Failure(Protocol.MISSING_JDK, jdk));
        } finally {
            if (script != null) {
                giveBack(root, script);
            }
            closeQuietly(output);
        }
    }

    /**
     * The targets with no selector of a compilation that another of the workspace has too: an included build's root project and a
     * project of the build that includes it may have one path, and the command line would run one of them.
     */
    static List<Protocol.BuildTarget> withoutSharedSelectors(List<Protocol.BuildTarget> targets) {
        Map<String, Integer> counted = new HashMap<>();
        for (Protocol.BuildTarget target : targets) {
            // A task that Java's view of a module and its platforms both have is one.
            all(target).map(Protocol.Compilation::selector).filter(Objects::nonNull).distinct().forEach(selector -> counted.merge(selector, 1, Integer::sum));
        }
        if (counted.values().stream().allMatch(count -> count == 1)) {
            return targets;
        }
        UnaryOperator<List<Protocol.Compilation>> without = compilations -> compilations.stream()
                .map(one -> one.selector() != null && counted.get(one.selector()) > 1 ? one.withoutSelector() : one).toList();
        List<Protocol.BuildTarget> kept = new ArrayList<>();
        for (Protocol.BuildTarget target : targets) {
            Protocol.BuildTarget one = target.compilations() == null ? target : target.with(target.jvmBuildTarget(), target.runEnvironment(), target.sourceSets(),
                    target.mainClasses(), without.apply(target.compilations()));
            kept.add(target.platforms() == null ? one : one.with(target.platforms().with(without.apply(target.platforms().compilations()))));
        }
        return kept;
    }

    private static Stream<Protocol.Compilation> all(Protocol.BuildTarget target) {
        return Stream.concat(target.compilations() == null ? Stream.empty() : target.compilations().stream(),
                target.platforms() == null ? Stream.empty() : target.platforms().compilations().stream());
    }

    /** A folder as the disk has it, links followed and in its own case; as it was given where the disk does not say. */
    private static String real(String folder) {
        try {
            return Path.of(folder).toRealPath().toString();
        } catch (IOException gone) {
            return folder;
        }
    }

    private static void refuseOld(GradleVersion version) {
        if (version.getBaseVersion().compareTo(MINIMUM) < 0) {
            throw new Problems.Problem("Gradle " + version.getVersion() + " is older than " + MINIMUM.getVersion()
                    + ", which Wayfarer imports. Update the wrapper with 'gradle wrapper --gradle-version " + MINIMUM.getVersion() + "' or later.");
        }
    }

    private static final Pattern DISTRIBUTION = Pattern.compile("gradle-(\\d+(?:\\.\\d+)*(?:-[A-Za-z0-9.-]+?)?)-(?:bin|all)\\.zip$");

    /**
     * The Gradle the wrapper's distributionUrl names (gradle-8.4-bin.zip, gradle-9.0.0-rc-1-all.zip); null where there is no
     * wrapper or its URL names no version, as a company mirror's may not.
     */
    static GradleVersion wrapperVersion(Path root) {
        String url = properties(root.resolve("gradle").resolve("wrapper").resolve("gradle-wrapper.properties")).getProperty("distributionUrl");
        Matcher named = url == null ? null : DISTRIBUTION.matcher(url.strip());
        if (named == null || !named.find()) {
            return null;
        }
        try {
            return GradleVersion.version(named.group(1));
        } catch (IllegalArgumentException unreadable) {
            return null;
        }
    }

    /** Whether the wrapper's Gradle runs on a Java release; on none where the wrapper names no version. */
    static IntPredicate wrapperRunsOn(Path root) {
        GradleVersion version = wrapperVersion(root);
        return release -> version != null && ImportJvms.runsGradle(release, version);
    }

    /** The project of the root build whose script failed; null where the failure names none (the settings, the root's own). */
    private static String failedProject(Throwable failure) {
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            Matcher named = FAILED_PROJECT.matcher(String.valueOf(cause.getMessage()));
            if (named.find()) {
                return named.group(1);
            }
        }
        return null;
    }

    /** A project left unconfigured: where it is, why, and the JDK it asks for where the want of it is why. */
    private static Protocol.BuildTarget unconfigured(Protocol.BuildTarget target, Throwable failure) {
        Protocol.Requirement jdk = missingJdk(failure);
        Protocol.JvmEnvironment environment = jdk == null ? target.jvmBuildTarget() : new Protocol.JvmEnvironment(null, jdk.feature(), null, jdk);
        return new Protocol.BuildTarget(target.id(), target.build(), target.path(), target.displayName(), target.baseDirectory(), target.languageIds(), environment, environment,
                List.of(), target.tasks(), List.of(), target.activeProfiles(), target.absentLibraries(), deepest(failure), target.siblings(), List.of());
    }

    private static final Pattern TOOLCHAIN = Pattern.compile("languageVersion=(\\d+)(?:, vendor=([^,}]+))?");

    /** The toolchain Gradle looked for in vain; null where something else failed. */
    private static Protocol.Requirement missingJdk(Throwable failure) {
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            Matcher asked = TOOLCHAIN.matcher(String.valueOf(cause.getMessage()));
            if (asked.find()) {
                String vendor = asked.group(2);
                return new Protocol.Requirement(null, Integer.valueOf(asked.group(1)), vendor == null || vendor.contains("any") ? null : vendor.strip(), "gradle-toolchain");
            }
        }
        return null;
    }

    private static String deepest(Throwable failure) {
        String said = failure.getClass().getSimpleName();
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            if (cause.getMessage() != null && !cause.getMessage().isBlank()) {
                said = cause.getMessage().strip();
            }
        }
        return Redaction.of(said);
    }

    private ProjectConnection connect(Path root, Protocol.ImportParams params) {
        GradleConnector connector = GradleConnector.newConnector().forProjectDirectory(root.toFile());
        boolean wrapper = Files.isRegularFile(root.resolve("gradle").resolve("wrapper").resolve("gradle-wrapper.properties"));
        if (!wrapper) {
            Path installation = resolveInstallation(params.buildTool());
            if (installation == null) {
                throw new Problems.Problem(root + " has no Gradle wrapper (gradle/wrapper/gradle-wrapper.properties), and no Gradle "
                        + "installation was found in Settings, GRADLE_HOME, or PATH. Add the wrapper with 'gradle wrapper', or install Gradle.");
            }
            connector.useInstallation(installation.toFile());
        } else {
            connector.useBuildDistribution();
        }
        if (DAEMONS != null) {
            // Not in the public API (gradle/gradle#2408): a Gradle that passes over it keeps its daemons with the user's.
            DefaultGradleConnector kept = (DefaultGradleConnector) connector;
            kept.daemonBaseDir(DAEMONS.toFile());
            kept.daemonMaxIdleTime(20, TimeUnit.MINUTES);
        }
        return connector.connect();
    }

    private static Path daemons() {
        String folder = System.getenv("WAYFARER_GRADLE_DAEMONS");
        return folder == null || folder.isBlank() ? null : Path.of(folder);
    }

    private static Path resolveInstallation(String configured) {
        if (configured != null && !configured.isBlank()) {
            return Path.of(configured);
        }
        String gradleHome = System.getenv("GRADLE_HOME");
        if (gradleHome != null && !gradleHome.isBlank() && Files.isDirectory(Path.of(gradleHome))) {
            return Path.of(gradleHome);
        }
        String pathEnv = System.getenv("PATH");
        if (pathEnv == null || pathEnv.isBlank()) {
            return null;
        }
        boolean windows = System.getProperty("os.name", "").toLowerCase().contains("win");
        String[] names = windows ? new String[]{"gradle.bat", "gradle.cmd", "gradle"} : new String[]{"gradle"};
        for (String dir : pathEnv.split(java.io.File.pathSeparator)) {
            if (dir.isBlank()) continue;
            for (String name : names) {
                Path candidate = Path.of(dir, name);
                if (Files.isRegularFile(candidate)) {
                    Path bin = candidate.toAbsolutePath().normalize().getParent();
                    if (bin != null && "bin".equalsIgnoreCase(bin.getFileName().toString()) && bin.getParent() != null) {
                        return bin.getParent();
                    }
                }
            }
        }
        return null;
    }

    /** The JDK homes a project's toolchain names are its own; a module without one compiles on the import JDK. */
    private static Protocol.BuildTarget withImportHome(Protocol.BuildTarget target, Protocol.Jvm importJvm) {
        Protocol.JvmEnvironment compile = fill(target.jvmBuildTarget(), importJvm);
        Protocol.JvmEnvironment run = fill(target.runEnvironment(), importJvm);
        return target.with(compile, run, target.sourceSets(), target.mainClasses(), target.compilations());
    }

    private static Protocol.JvmEnvironment fill(Protocol.JvmEnvironment environment, Protocol.Jvm importJvm) {
        if (environment == null) {
            return null;
        }
        Integer version = environment.javaVersion() != null ? environment.javaVersion() : importJvm.feature();
        if (environment.javaHome() == null && environment.required() != null) {
            // A toolchain Gradle did not find stays without a home: the host looks for it in the IDE's table next.
            return new Protocol.JvmEnvironment(null, version, environment.vendor(), environment.required());
        }
        String home = environment.javaHome() != null ? environment.javaHome() : importJvm.home();
        return new Protocol.JvmEnvironment(home, version, environment.vendor() != null ? environment.vendor() : Jvms.at(Path.of(home)).vendor(),
                environment.required());
    }

    private static List<String> rootInputs(Path root) {
        List<String> inputs = new ArrayList<>();
        for (String name : List.of("settings.gradle.kts", "settings.gradle", "gradle.properties", "gradle/libs.versions.toml",
                "gradle/wrapper/gradle-wrapper.properties", "gradle/gradle-daemon-jvm.properties")) {
            inputs.add(root.resolve(name).toString());
        }
        String userHome = System.getenv("GRADLE_USER_HOME");
        Path gradleHome = userHome != null && !userHome.isBlank() ? Path.of(userHome) : Path.of(System.getProperty("user.home"), ".gradle");
        inputs.add(gradleHome.resolve("gradle.properties").toString());
        inputs.addAll(BuildInputs.jdkFiles(root));
        return inputs;
    }

    /** An evaluation that has the init script is over: the next has it, or it goes where that has one of its own by now. */
    private void giveBack(Path root, Path script) {
        synchronized (initScripts) {
            if (initScripts.putIfAbsent(root, script) == null) {
                return;
            }
        }
        deleteQuietly(script);
    }

    /** The init script, for one evaluation until it is given back; written once per workspace and host, but for evaluations at the same time. It puts the staged gradle-model.jar on the
     * build's init classpath. */
    private Path takeInitScript(Path root) {
        synchronized (initScripts) {
            Path script = initScripts.remove(root);
            if (script != null && Files.isRegularFile(script)) {
                return script;
            }
            Path jar = Stage.folder().resolve("lib").resolve("gradle-model.jar");
            String path = jar.toAbsolutePath().toString().replace("\\", "/");
            String model = "initscript {\n"
                    + "    dependencies { classpath files('" + path.replace("'", "\\'") + "') }\n"
                    + "}\n"
                    + "// Wayfarer Wanderer: registers the builder of its project model in each project (the registry is per project).\n"
                    + "allprojects {\n"
                    + "    apply plugin: wayfarer.gradle.WayfarerModelPlugin\n"
                    + "}\n"
                    + "// A project whose script fails is there with no script, so that the others can be read.\n"
                    + "if (gradle.parent == null) gradle.settingsEvaluated { settings ->\n"
                    + "    (System.getProperty('" + UNCONFIGURED + "') ?: '').split(',').findAll { it }.each { path ->\n"
                    + "        settings.findProject(path)?.buildFileName = 'wayfarer-left-unconfigured.gradle'\n"
                    + "    }\n"
                    + "}\n";
            try {
                Path written = Files.createTempFile("wayfarer-model-", ".gradle");
                Files.writeString(written, model + StoppedDaemon.saying(written), StandardCharsets.UTF_8);
                written.toFile().deleteOnExit();
                return written;
            } catch (IOException failure) {
                throw new Problems.Problem("the project host could not write its Gradle init script: " + failure.getMessage(), failure);
            }
        }
    }

    private static String say(Path root, Throwable failure) {
        // The Tooling API wraps the build's own failure; its deepest messages say what is wrong in the build.
        List<String> messages = new ArrayList<>();
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            String message = cause.getMessage();
            if (message != null && !message.isBlank() && messages.stream().noneMatch(message::contains)) {
                messages.add(message.strip());
            }
        }
        String detail = messages.isEmpty() ? failure.getClass().getSimpleName() : String.join(" > ", messages.subList(Math.max(0, messages.size() - 3), messages.size()));
        return "Gradle could not evaluate " + root + ": " + detail;
    }

    private static void deleteQuietly(Path file) {
        try {
            Files.deleteIfExists(file);
        } catch (IOException ignored) {
            // Written anew by the next build.
        }
    }

    private static void closeQuietly(OutputStream output) {
        try {
            output.close();
        } catch (IOException ignored) {
            // Standard error gone: nothing is left to tell.
        }
    }

    private static void closeQuietly(ProjectConnection connection) {
        try {
            connection.close();
        } catch (RuntimeException ignored) {
            // Gone already.
        }
    }

    static Properties properties(Path file) {
        Properties properties = new Properties();
        if (Files.isRegularFile(file)) {
            try (InputStream in = Files.newInputStream(file)) {
                properties.load(in);
            } catch (IOException unreadable) {
                System.err.println("wayfarer gradle: could not read " + file + ": " + unreadable);
            }
        }
        return properties;
    }
}
