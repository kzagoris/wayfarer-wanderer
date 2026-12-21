package wayfarer.host;

import com.google.gson.JsonElement;
import java.util.List;
import java.util.Map;

/**
 * The host's protocol, one UTF-8 JSON object per line on stdio, shaped like Passenger's project host. A request is
 * {@code {"id":N,"method":"…","params":{…}}}. A reply is {@code {"id":N,"partial":…}}, {@code {"id":N,"result":…}}
 * or {@code {"id":N,"error":"…"}}, with a {@link Failure} under {@code failure} where the window can offer a way out. The first line, id 0, says which protocol and JVM the host runs on, or why it cannot
 * start. Names in the model follow the Build Server Protocol: build targets, sources, dependency modules and JVM
 * environments. The golden examples under {@code protocol/} are read by the tests on both sides.
 *
 * <p>What a module is, is said apart from what it is called: a {@link BuildTarget}'s {@code id} and {@code displayName} are
 * what the person and the build tool's command line name it by, and may be another's too; the {@link Build} it is in and its
 * {@code path} there are its own alone, and are what a {@link Reference} names.
 */
public final class Protocol {
    public static final int VERSION = 4;

    public static final String IMPORT = "import";
    public static final String CANCEL = "cancel";
    public static final String PING = "ping";

    /**
     * The longest answer written, in bytes and so no more characters than that, as the app reads no longer one
     * (HostProtocol.LongestAnswer, the same number): twice what Elasticsearch's 543 modules take, and as much as a host of
     * 512 MB has room for beside the model it writes.
     */
    static final int LONGEST_ANSWER = 128 * 1024 * 1024;

    private Protocol() {
    }

    public record Request(int id, String method, JsonElement params) {
    }

    /** What an error is, beside its words: {@code kind} says which; a {@link #MISSING_JDK} names the {@code jdk} asked for. */
    public record Failure(String kind, Requirement jdk) {
    }

    /** The whole import waits for a JDK that no JDK of the table meets. */
    public static final String MISSING_JDK = "missing-jdk";

    /** The first line's result. */
    public record Ready(int protocol, Jvm java, long pid) {
    }

    /** A JVM as the host knows it: its home, version string, feature release and vendor. */
    public record Jvm(String home, String version, Integer feature, String vendor) {
    }

    public record CancelParams(int request) {
    }

    /**
     * Import the workspace at {@code folder}. {@code jdk} is the home of the JDK the workspace resolved to on this
     * machine, if any, and {@code jdkRequired} what the workspace asks for (its {@code .wayfarer/project.json}), met or
     * not; {@code mavenProfiles} the profiles it asks for beyond Maven's own activation (a leading '-' turns one off), and
     * {@code buildTool} an installation to use where the workspace has no wrapper. {@code jdks} are the JDKs the IDE's
     * table holds, by name: the host chooses among these and never searches the disk for JDKs itself.
     * {@code pathVariables} are the IntelliJ path variables ({@code $NAME$} in project files) and {@code globalLibraries}
     * the IDE's application-level libraries, Wayfarer's own first and then IntelliJ's, which IntelliJ projects refer to.
     */
    public record ImportParams(String folder, long generation, String jdk, Requirement jdkRequired, List<String> mavenProfiles, String buildTool, List<Jdk> jdks,
            Map<String, String> pathVariables, List<Library> globalLibraries) {
        public ImportParams(String folder, long generation, String jdk, Requirement jdkRequired, List<String> mavenProfiles, String buildTool, List<Jdk> jdks) {
            this(folder, generation, jdk, jdkRequired, mavenProfiles, buildTool, jdks, null, null);
        }
    }

    /**
     * A library as IntelliJ keeps one: its name, its class roots as IntelliJ writes them (jar:// or file:// URLs with
     * macros), and for a repository library its Maven coordinates and whether its dependencies come with it.
     */
    public record Library(String name, List<String> classes, String mavenId, Boolean transitive) {
    }

    /** A JDK of the IDE's table: the name projects refer to it by, its home, version string, feature release and vendor. */
    public record Jdk(String name, String home, String version, Integer feature, String vendor) {
    }

    /** A partial answer to an import: one build target as soon as it is evaluated. */
    public record TargetEvaluated(BuildTarget target) {
    }

    /**
     * A partial answer to an import: what the evaluation is doing now, in the build tool's words ("Configure project
     * :core") or the host's ("Starting Gradle"). While a file downloads, {@code done} and {@code total} are its bytes so
     * far and in all ({@code total} null when the server did not say).
     */
    public record ImportStep(String text, Long done, Long total) {
    }

    public record StepTaken(ImportStep step) {
    }

    /** A partial answer to an import: one line the build tool printed, as the person would read it in a terminal. */
    public record OutputLine(String output) {
    }

    /**
     * One build of the workspace: {@code path} is what the build tool itself tells it by, {@code root} its folder. Gradle has
     * one for the build imported (":"), each build it includes (":tools") and each buildSrc (":lib:buildSrc"); Maven and
     * IntelliJ have the one, ":". Two paths of one root are one build, reached by two routes.
     */
    public record Build(String path, String root) {
    }

    /**
     * A module of the workspace, or one of its source sets, that another uses: its {@link Build#path}, its
     * {@link BuildTarget#path} there and the {@link SourceSet#key} (null for the module). Where the importer cannot say
     * which it is, {@code unresolved} says why.
     */
    public record Reference(String build, String module, String sourceSet, String unresolved) {
        public static Reference to(String module, String sourceSet) {
            return new Reference(ROOT_BUILD, module, sourceSet, null);
        }

        public static Reference unresolved(String why) {
            return new Reference(null, null, null, why);
        }
    }

    /** The {@link Build#path} of the build that was opened. */
    public static final String ROOT_BUILD = ":";

    /** The answer to an import: the whole model of one generation. */
    public record WorkspaceResult(
            long generation,
            String root,
            String buildSystem,
            String buildFile,
            Jvm importJvm,
            List<Build> builds,
            List<BuildTarget> targets,
            List<BuildInput> buildInputs,
            String outputRoot) {
    }

    /** A file the evaluation read, stamped as it was read: last write in milliseconds since the epoch, and length (-1 absent). */
    public record BuildInput(String path, long modified, long length) {
    }

    /**
     * One module, {@code path} in the {@code build} of that {@link Build#path}: Gradle's path of the project there (":kit"), or
     * where its descriptor lies in the build ("core/pom.xml", "core/core.iml"). {@code jvmBuildTarget} is the JDK it compiles with and {@code runEnvironment} the JDK it runs on;
     * {@code problem} says why part of it could not be evaluated while the rest stands.
     */
    public record BuildTarget(
            String id,
            String build,
            String path,
            String displayName,
            String baseDirectory,
            List<String> languageIds,
            JvmEnvironment jvmBuildTarget,
            JvmEnvironment runEnvironment,
            List<SourceSet> sourceSets,
            List<String> tasks,
            List<MainClass> mainClasses,
            List<String> activeProfiles,
            List<String> absentLibraries,
            String problem,
            List<Sibling> siblings,
            List<Compilation> compilations) {
        /** This one with what an evaluator or a later step makes anew of it; the rest is as it was. */
        BuildTarget with(JvmEnvironment compile, JvmEnvironment run, List<SourceSet> sets, List<MainClass> mains, List<Compilation> compiled) {
            return new BuildTarget(id, build, path, displayName, baseDirectory, languageIds, compile, run, sets, tasks, mains, activeProfiles, absentLibraries,
                    problem, siblings, compiled);
        }
    }

    /**
     * One run of a compiler that the build has. {@code name} is the build tool's own of what runs it, which no other of the module
     * has: Gradle's task ("compileJava"), Maven's goal and execution ("compile@java9") or IntelliJ's "main" and "test"; where only
     * the set is known, its language and that set's ("kotlin:main"). {@code language} is java or kotlin and {@code target} jvm.
     *
     * <p>{@code sourceSets} are the {@link SourceSet#key}s whose sources it takes, and {@code unplaced} says what of them is in no
     * set and why. {@code selector} runs it alone on the build tool's command line, null where nothing is known to.
     * {@code compiler} is what it compiles with, null where {@code unknown} says why that is not known. {@code jdk} is what it runs
     * on, null for the module's; one with neither a home nor a requirement is not known. {@code observed} says its sets were told
     * by the files there at import, as of a Gradle task that is no set's own: a file added since may be in another.
     */
    public record Compilation(
            String name,
            String language,
            String target,
            boolean test,
            List<String> sourceSets,
            String unplaced,
            String selector,
            List<String> outputs,
            Compiler compiler,
            String unknown,
            JvmEnvironment jdk,
            boolean observed) {
        Compilation with(JvmEnvironment other) {
            return new Compilation(name, language, target, test, sourceSets, unplaced, selector, outputs, compiler, unknown, other, observed);
        }

        /** This one with no selector, as another would have the same. */
        Compilation withoutSelector() {
            return new Compilation(name, language, target, test, sourceSets, unplaced, null, outputs, compiler, unknown, jdk, observed);
        }
    }

    /**
     * What a Maven module depends on of another module of its build, by type and classifier ("" for none): its classes, its
     * test jar or another file it packages, each there from another phase. {@code scope} is Maven's, or {@code packaged} where
     * a plugin takes the file itself. {@code target} is the module {@code module} names.
     */
    public record Sibling(String module, String type, String classifier, String scope, Reference target) {
    }

    /**
     * A JDK a module compiles or runs with. {@code required} is what the module asks for, from its build's own
     * declaration or the project's; a {@code javaHome} of null with a requirement means no JDK in the table meets it.
     */
    public record JvmEnvironment(String javaHome, Integer javaVersion, String vendor, Requirement required) {
    }

    /**
     * A JDK asked for: a name in the IDE's table, a feature release and a distribution (temurin, corretto, …), any of
     * them null, and where the request came from: gradle-toolchain, maven-release, idea, project or gradle-daemon.
     */
    public record Requirement(String name, Integer feature, String vendor, String source) {
    }

    /**
     * {@code key} tells the set from the module's others, which its {@code name} may not: "main", or "execution:main" for what a
     * Maven execution of that name compiles. {@code compile} is the {@link Compilation#name} of the compilation that makes its
     * Java's classes: how, and on which JDK, is said there alone. A set that has none says in {@code compiler} and {@code jdk}
     * how it would be compiled, for the editor to read it by; null for nothing said.
     */
    public record SourceSet(
            String id,
            String key,
            String name,
            boolean test,
            List<SourceItem> sources,
            List<String> outputs,
            Map<String, List<DependencyModule>> dependencyModules,
            Compiler compiler,
            JvmEnvironment jdk,
            List<LanguageSources> languages,
            List<Generator> generators,
            String compile) {
        SourceSet with(JvmEnvironment other) {
            return new SourceSet(id, key, name, test, sources, outputs, dependencyModules, compiler, other, languages, generators, compile);
        }
    }

    /**
     * A folder of sources the build writes, there yet or not, and what writes them: Gradle's tasks by path, or Maven's plugin
     * goals ({@code protobuf-maven-plugin:compile}), whose own folders under {@code path} only they know.
     */
    public record Generator(String path, List<String> producers) {
    }

    /**
     * A set's sources in a JVM language other than Java and Kotlin (groovy, scala, aspectj), whose classes its Java may use:
     * the folders they are among, and the task that compiles them (Gradle's path of it; null where a phase does).
     */
    public record LanguageSources(String language, List<String> folders, String task) {
    }

    /**
     * How the build compiles Java, as it has it: what it does not say is null. {@code arguments} are the compiler's raw ones, in
     * order, and may say more of what the other fields do (--release, -proc:none). {@code proc} is the processing the build
     * names, null where it leaves it to javac; {@code processorPath} null where processors come from the compile classpath;
     * {@code generated} the folder their sources go to.
     *
     * <p>{@code origin} is where what is said is from: declared (the build's files name it), effective (the build tool evaluated
     * it, and does not tell who set it) or inferred (a default worked out for it); {@code origins} are the fields, by name, for
     * which it is another, unknown among them where a part could not be read. Null for none.
     */
    public record Compiler(
            String source,
            String target,
            String release,
            Boolean preview,
            Boolean parameters,
            String encoding,
            List<String> includes,
            List<String> excludes,
            List<String> arguments,
            String proc,
            List<String> processorPath,
            List<String> processors,
            String generated,
            String origin,
            Map<String, String> origins) {
        /** Its words without its arguments, any of which may be a secret: a record holding it says it through this. */
        @Override
        public String toString() {
            return "Compiler[source=" + source + ", target=" + target + ", release=" + release + ", arguments="
                    + (arguments == null ? "null" : arguments.size() + " withheld") + ", proc=" + proc + ", origin=" + origin + "]";
        }
    }

    /** A source or resource root; {@code kind} is java, kotlin or resources. */
    public record SourceItem(String uri, String kind, boolean generated) {
    }

    /**
     * One classpath entry, in order: its file, and either the library coordinates (group:artifact:version[:classifier])
     * or the source set whose outputs it is: {@code moduleRef} its id, to show, and {@code target} which it is. The {@code path}
     * is null of what is known to be used and not which file it is: no other's stands in for it.
     */
    public record DependencyModule(String path, String coordinates, String moduleRef, Reference target) {
        /** A library's file. */
        public DependencyModule(String path, String coordinates) {
            this(path, coordinates, null, null);
        }

        static DependencyModule unresolved(String coordinates, String why) {
            return new DependencyModule(null, coordinates, null, Reference.unresolved(why));
        }
    }

    /**
     * {@code origin} is configured (the build names it) or discovered (a source scan found it); {@code sourceSet} is the
     * source set whose sources declare it, whose runtime classpath launches it (null: main).
     */
    public record MainClass(String className, String sourcePath, String origin, String sourceSet) {
        public MainClass(String className, String sourcePath, String origin) {
            this(className, sourcePath, origin, null);
        }
    }
}
