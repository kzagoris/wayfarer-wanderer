package wayfarer.host;

import com.google.gson.JsonElement;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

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
    public static final int VERSION = 5;

    public static final String IMPORT = "import";
    public static final String CANCEL = "cancel";
    public static final String PING = "ping";

    /**
     * The longest answer written, in bytes and so no more characters than that, as the app reads no longer one
     * (HostProtocol.LongestAnswer, the same number): twice what Elasticsearch's 543 modules take, and as much as a host of
     * 512 MB has room for beside the model it writes.
     */
    static final int LONGEST_ANSWER = 128 * 1024 * 1024;

    /**
     * The most entries of one list of a Kotlin compilation, the longest value of one, and the most characters of its lists
     * together that are written (JvmKotlinSettings has the same numbers): many times what a compile of the largest builds has.
     * One over is told as not read and why, and never cut short.
     */
    static final int MOST_ENTRIES = 2_000;
    static final int LONGEST_VALUE = 32 * 1024;
    static final int LONGEST_LISTS = 1024 * 1024;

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
     * {@code compiler} is what a Java one compiles with and {@code kotlin} what a Kotlin one does, null where {@code unknown} says
     * why that is not known; beside a {@code kotlin} it says what of it could not be read, and why. {@code jdk} is what it runs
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
            KotlinCompiler kotlin,
            String unknown,
            JvmEnvironment jdk,
            boolean observed) {
        /** Whoever makes one, or reads it of a build tool's answer, it holds nothing of Kotlin's over the limits, nor what says two things. */
        public Compilation {
            if (kotlin != null) {
                List<String> over = new ArrayList<>();
                kotlin = kotlin.bounded(over);
                if (!over.isEmpty()) {
                    unknown = (unknown == null ? "" : unknown + "; ") + String.join("; ", over);
                }
                kotlin.check("compilation " + name, unknown);
            }
        }

        Compilation with(JvmEnvironment other) {
            return new Compilation(name, language, target, test, sourceSets, unplaced, selector, outputs, compiler, kotlin, unknown, other, observed);
        }

        /** This one with no selector, as another would have the same. */
        Compilation withoutSelector() {
            return new Compilation(name, language, target, test, sourceSets, unplaced, null, outputs, compiler, kotlin, unknown, jdk, observed);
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

    /**
     * How the build compiles Kotlin for the JVM, as it has it: strings as the build writes them, lists in its order with what it
     * repeats. Each is one of four things, by its name in {@code origins}: null and not there for one that nothing sets;
     * a value, an empty one too, from where {@code origins} or else {@code origin} says (declared, effective or inferred, as {@link Compiler}'s); null and
     * {@code unsupported} for a setting this version of the build's Kotlin plugin does not have; or null and {@code unknown} for
     * one it has that could not be read, and {@link Compilation#unknown} says why.
     *
     * <p>{@code arguments} are the free ones, which may say more of what the other fields do. {@code friends} are the files whose
     * internal declarations it sees, as the build passes them ({@link Friend}). {@code generated} are the source folders a generator writes for it,
     * and {@code javaOutputs} the class folders of the Java compiled beside it.
     */
    public record KotlinCompiler(
            String pluginVersion,
            String languageVersion,
            String apiVersion,
            String jvmTarget,
            String moduleName,
            String jdkHome,
            String jdkRelease,
            Boolean noJdk,
            Boolean noStdlib,
            Boolean noReflect,
            Boolean javaParameters,
            Boolean progressive,
            String jvmDefault,
            Boolean allWarningsAsErrors,
            List<String> optIn,
            List<String> arguments,
            List<String> pluginClasspath,
            List<PluginOption> pluginOptions,
            List<Friend> friends,
            List<String> generated,
            List<String> javaOutputs,
            String origin,
            Map<String, String> origins) {
        /** This one without what is over the limits, each told as not read, and why added to {@code over}. */
        KotlinCompiler bounded(List<String> over) {
            Bounds bounds = new Bounds(over, origins);
            KotlinCompiler kept = new KotlinCompiler(bounds.value("pluginVersion", pluginVersion), bounds.value("languageVersion", languageVersion),
                    bounds.value("apiVersion", apiVersion), bounds.value("jvmTarget", jvmTarget), bounds.value("moduleName", moduleName),
                    bounds.value("jdkHome", jdkHome), bounds.value("jdkRelease", jdkRelease), noJdk, noStdlib, noReflect, javaParameters, progressive,
                    bounds.value("jvmDefault", jvmDefault), allWarningsAsErrors, bounds.list("optIn", optIn), bounds.list("arguments", arguments),
                    bounds.list("pluginClasspath", pluginClasspath), bounds.list("pluginOptions", pluginOptions), bounds.list("friends", friends),
                    bounds.list("generated", generated), bounds.list("javaOutputs", javaOutputs), origin, bounds.origins);
            return over.isEmpty() ? this : kept;
        }

        private static final Set<String> SET = Set.of("declared", "effective", "inferred");
        private static final Set<String> NONE = Set.of("unsupported", "unknown");

        /** Refuses one that says two things of an option, or a value and not where it is from; HostModel in the app asks the same. */
        void check(String of, String unknown) {
            if (origin != null && !SET.contains(origin)) {
                throw new IllegalArgumentException(of + " has its settings from what is no origin");
            }
            Map<String, Object> values = new LinkedHashMap<>();
            values.put("pluginVersion", pluginVersion);
            values.put("languageVersion", languageVersion);
            values.put("apiVersion", apiVersion);
            values.put("jvmTarget", jvmTarget);
            values.put("moduleName", moduleName);
            values.put("jdkHome", jdkHome);
            values.put("jdkRelease", jdkRelease);
            values.put("noJdk", noJdk);
            values.put("noStdlib", noStdlib);
            values.put("noReflect", noReflect);
            values.put("javaParameters", javaParameters);
            values.put("progressive", progressive);
            values.put("jvmDefault", jvmDefault);
            values.put("allWarningsAsErrors", allWarningsAsErrors);
            values.put("optIn", optIn);
            values.put("arguments", arguments);
            values.put("pluginClasspath", pluginClasspath);
            values.put("pluginOptions", pluginOptions);
            values.put("friends", friends);
            values.put("generated", generated);
            values.put("javaOutputs", javaOutputs);
            Map<String, String> from = origins == null ? Map.of() : origins;
            if (!values.keySet().containsAll(from.keySet())) {
                throw new IllegalArgumentException(of + " says where an option is from that is none of Kotlin's");
            }
            values.forEach((name, value) -> {
                String own = from.containsKey(name) ? String.valueOf(from.get(name)) : value == null ? null : origin;
                if (value == null ? own != null && !NONE.contains(own) : own == null || !SET.contains(own)) {
                    throw new IllegalArgumentException(of + (value == null ? " has no " : " has its ") + name + (own == null ? ", and does not say from where" : ", and says otherwise of where it is from"));
                }
                if ("unknown".equals(own) && (unknown == null || unknown.isBlank())) {
                    throw new IllegalArgumentException(of + " could not have its " + name + " read, and does not say why");
                }
            });
        }

        /** Its words without what may be a secret: its arguments, and its plugins' options. */
        @Override
        public String toString() {
            return "KotlinCompiler[pluginVersion=" + pluginVersion + ", languageVersion=" + languageVersion + ", apiVersion=" + apiVersion + ", jvmTarget="
                    + jvmTarget + ", arguments=" + withheld(arguments) + ", pluginOptions=" + withheld(pluginOptions) + ", origin=" + origin + "]";
        }

        private static String withheld(List<?> list) {
            return list == null ? "null" : list.size() + " withheld";
        }
    }

    /** An option of a Kotlin compiler plugin, by the plugin's id. */
    public record PluginOption(String plugin, String key, String value) {
        /** Without any of it: where it is taken out of words that say something else, any part may be a secret. */
        @Override
        public String toString() {
            return "PluginOption[withheld]";
        }

        int length() {
            return String.valueOf(plugin).length() + String.valueOf(key).length() + String.valueOf(value).length();
        }
    }

    /**
     * A file or folder whose internal declarations a Kotlin compile sees. {@code target} is the source set whose classes it is, where
     * the build says which: another module may write to the same folder. Null where only the file is known.
     */
    public record Friend(String path, Reference target) {
    }

    /** What of a Kotlin compilation's settings is within the limits. */
    private static final class Bounds {
        private final List<String> over;
        Map<String, String> origins;
        private int length;

        Bounds(List<String> over, Map<String, String> origins) {
            this.over = over;
            this.origins = origins;
        }

        String value(String name, String value) {
            return value == null || value.length() <= LONGEST_VALUE ? value : unread(name, "is longer than " + LONGEST_VALUE + " characters");
        }

        <T> List<T> list(String name, List<T> list) {
            if (list == null) {
                return null;
            }
            if (list.size() > MOST_ENTRIES) {
                return unread(name, "has more than " + MOST_ENTRIES + " entries");
            }
            long own = 0;
            for (T entry : list) {
                int size = entry instanceof PluginOption option ? option.length() : String.valueOf(entry instanceof Friend friend ? friend.path() : entry).length();
                if (size > LONGEST_VALUE) {
                    return unread(name, "has an entry longer than " + LONGEST_VALUE + " characters");
                }
                own += size;
            }
            if (length + own > LONGEST_LISTS) {
                return unread(name, "would make its lists longer than " + LONGEST_LISTS + " characters");
            }
            length += (int) own;
            return list;
        }

        private <T> T unread(String name, String why) {
            origins = new LinkedHashMap<>(origins == null ? Map.of() : origins);
            origins.put(name, "unknown");
            over.add("its " + name + " " + why + ", which is not read");
            return null;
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
