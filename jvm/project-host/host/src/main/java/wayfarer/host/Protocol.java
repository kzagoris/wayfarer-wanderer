package wayfarer.host;

import com.google.gson.JsonElement;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Objects;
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
    public static final int VERSION = 6;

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
     * {@code androidVariant} is the variant of its Android modules the workspace asks for; null for the one chosen by a rule. With
     * {@code androidVariantProblem} what it asks for is no variant's name, for that reason, and none is chosen in its place.
     */
    public record ImportParams(String folder, long generation, String jdk, Requirement jdkRequired, List<String> mavenProfiles, String buildTool, List<Jdk> jdks,
            Map<String, String> pathVariables, List<Library> globalLibraries, String androidVariant, String androidVariantProblem) {
        public ImportParams(String folder, long generation, String jdk, Requirement jdkRequired, List<String> mavenProfiles, String buildTool, List<Jdk> jdks) {
            this(folder, generation, jdk, jdkRequired, mavenProfiles, buildTool, jdks, null, null);
        }

        public ImportParams(String folder, long generation, String jdk, Requirement jdkRequired, List<String> mavenProfiles, String buildTool, List<Jdk> jdks,
                Map<String, String> pathVariables, List<Library> globalLibraries) {
            this(folder, generation, jdk, jdkRequired, mavenProfiles, buildTool, jdks, pathVariables, globalLibraries, null, null);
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
     * which it is, {@code unresolved} says why. {@code compilation} is the one of the module's {@link Platforms} that made what is
     * used, where the build chose one of several (a target's, a variant's), and {@code compilationUnknown} why it is not known which; both null for any other.
     */
    public record Reference(String build, String module, String sourceSet, String unresolved, CompilationName compilation, String compilationUnknown) {
        public Reference {
            if (compilation != null && compilationUnknown != null) {
                throw new IllegalArgumentException("what is used says which compilation made it, and why that is not known");
            }
        }

        public Reference(String build, String module, String sourceSet, String unresolved) {
            this(build, module, sourceSet, unresolved, null, null);
        }

        public static Reference to(String module, String sourceSet) {
            return new Reference(ROOT_BUILD, module, sourceSet, null);
        }

        public static Reference unresolved(String why) {
            return new Reference(null, null, null, why);
        }
    }

    /** Which of a module's compilations one is: its {@link Compilation#name}, target and variant. */
    public record CompilationName(String name, String target, String variant) {
    }

    /** The {@link Build#path} of the build that was opened. */
    public static final String ROOT_BUILD = ":";

    /** The answer to an import: the whole model of one generation, {@code androidVariant} the one that was asked for. */
    public record WorkspaceResult(
            long generation,
            String root,
            String buildSystem,
            String buildFile,
            Jvm importJvm,
            List<Build> builds,
            List<BuildTarget> targets,
            List<BuildInput> buildInputs,
            String outputRoot,
            String androidVariant) {
        public WorkspaceResult(long generation, String root, String buildSystem, String buildFile, Jvm importJvm, List<Build> builds, List<BuildTarget> targets,
                List<BuildInput> buildInputs, String outputRoot) {
            this(generation, root, buildSystem, buildFile, importJvm, builds, targets, buildInputs, outputRoot, null);
        }
    }

    /** A file the evaluation read, stamped as it was read: last write in milliseconds since the epoch, and length (-1 absent). {@code platforms} is of one that only {@link Platforms} are read by. */
    public record BuildInput(String path, long modified, long length, boolean platforms) {
        public BuildInput(String path, long modified, long length) {
            this(path, modified, length, false);
        }

    }

    /**
     * One module, {@code path} in the {@code build} of that {@link Build#path}: Gradle's path of the project there (":kit"), or
     * where its descriptor lies in the build ("core/pom.xml", "core/core.iml"). {@code jvmBuildTarget} is the JDK it compiles with and {@code runEnvironment} the JDK it runs on;
     * {@code problem} says why part of it could not be evaluated while the rest stands. {@code platforms} is what a multiplatform
     * module or an Android one has beside that, null for any other: nothing but the Kotlin server's projection reads it.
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
            List<Compilation> compilations,
            Platforms platforms) {
        public BuildTarget(String id, String build, String path, String displayName, String baseDirectory, List<String> languageIds, JvmEnvironment jvmBuildTarget,
                JvmEnvironment runEnvironment, List<SourceSet> sourceSets, List<String> tasks, List<MainClass> mainClasses, List<String> activeProfiles,
                List<String> absentLibraries, String problem, List<Sibling> siblings, List<Compilation> compilations) {
            this(id, build, path, displayName, baseDirectory, languageIds, jvmBuildTarget, runEnvironment, sourceSets, tasks, mainClasses, activeProfiles,
                    absentLibraries, problem, siblings, compilations, null);
        }

        /** This one with what an evaluator or a later step makes anew of it; the rest is as it was. */
        BuildTarget with(JvmEnvironment compile, JvmEnvironment run, List<SourceSet> sets, List<MainClass> mains, List<Compilation> compiled) {
            return new BuildTarget(id, build, path, displayName, baseDirectory, languageIds, compile, run, sets, tasks, mains, activeProfiles, absentLibraries,
                    problem, siblings, compiled, platforms);
        }

        BuildTarget with(Platforms other) {
            return new BuildTarget(id, build, path, displayName, baseDirectory, languageIds, jvmBuildTarget, runEnvironment, sourceSets, tasks, mainClasses,
                    activeProfiles, absentLibraries, problem, siblings, compilations, other);
        }
    }

    /**
     * One run of a compiler that the build has. {@code name} is the build tool's own of what runs it, which no other of the module
     * has: Gradle's task ("compileJava"), Maven's goal and execution ("compile@java9") or IntelliJ's "main" and "test"; where only
     * the set is known, its language and that set's ("kotlin:main"). {@code language} is java or kotlin. {@code target} is jvm, and
     * of one in {@link Platforms} the {@link Target#name} it is for; {@code variant} is the Android variant it is of, null for none.
     * The three together are which one it is.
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
            String variant,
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
        public Compilation(String name, String language, String target, boolean test, List<String> sourceSets, String unplaced, String selector, List<String> outputs,
                Compiler compiler, KotlinCompiler kotlin, String unknown, JvmEnvironment jdk, boolean observed) {
            this(name, language, target, null, test, sourceSets, unplaced, selector, outputs, compiler, kotlin, unknown, jdk, observed);
        }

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
            return new Compilation(name, language, target, variant, test, sourceSets, unplaced, selector, outputs, compiler, kotlin, unknown, other, observed);
        }

        /** This one with no selector, as another would have the same. */
        Compilation withoutSelector() {
            return new Compilation(name, language, target, variant, test, sourceSets, unplaced, null, outputs, compiler, kotlin, unknown, jdk, observed);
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
     * how it would be compiled, for the editor to read it by; null for nothing said. {@code kotlin} is what a set of
     * {@link Platforms} has beside; null for any other.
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
            String compile,
            KotlinSet kotlin) {
        public SourceSet(String id, String key, String name, boolean test, List<SourceItem> sources, List<String> outputs, Map<String, List<DependencyModule>> dependencyModules,
                Compiler compiler, JvmEnvironment jdk, List<LanguageSources> languages, List<Generator> generators, String compile) {
            this(id, key, name, test, sources, outputs, dependencyModules, compiler, jdk, languages, generators, compile, null);
        }

        SourceSet with(JvmEnvironment other) {
            return new SourceSet(id, key, name, test, sources, outputs, dependencyModules, compiler, other, languages, generators, compile, kotlin);
        }
    }

    /**
     * What a multiplatform module, or an Android one, is compiled for: its {@code targets}, its Kotlin source sets (each with a
     * {@link KotlinSet}) and the compilations of those. Apart from the module's own sets and compilations, which are Java's view of it
     * and may have a set of the same key. A set is for each target one of whose compilations has it: there is no other word for it. Of an
     * Android module the sets and compilations are those of its selected variant alone. Only what a set is compiled with is in its
     * {@code dependencyModules}, under {@code compile}: the import does not ask what it runs with.
     */
    public record Platforms(List<Target> targets, List<SourceSet> sourceSets, List<Compilation> compilations, Android android, List<String> problems) {
        /** The same as the app asks of what it is given ({@code HostModel}): {@code malformed-platforms.json} has what both refuse. */
        public Platforms {
            Set<String> names = new LinkedHashSet<>();
            Map<String, SourceSet> sets = new LinkedHashMap<>();
            Map<CompilationName, Compilation> known = new LinkedHashMap<>();
            require(targets != null && sourceSets != null && compilations != null && problems != null, "its platforms lack a list of what they have");
            require(problems.stream().noneMatch(problem -> problem == null || problem.isBlank()), "a problem of its platforms says nothing");
            require(android == null || android.selected() != null || sourceSets.isEmpty() && compilations.isEmpty(), "an Android module has source sets of a variant, and none selected");
            for (Target target : targets) {
                require(target != null && target.name() != null && !target.name().isBlank() && names.add(target.name()), "a target has no name, or that of another");
                require(target.platform() != null && Target.PLATFORMS.contains(target.platform()), "a target is for a platform that is none");
                require(target.wasm() == null || target.platform().equals("wasm") && Set.of("js", "wasi").contains(target.wasm()), "a target is for a Wasm that is none");
            }
            for (SourceSet set : sourceSets) {
                require(set != null && set.key() != null && sets.putIfAbsent(set.key(), set) == null, "a source set of its platforms has no key, or that of another");
                require(set.kotlin() != null && set.compile() == null && set.compiler() == null, "a source set of its platforms lacks what Kotlin has of it, or has what Java does");
            }
            for (Compilation one : compilations) {
                require(one != null && one.name() != null && !one.name().isBlank(), "a compilation of its platforms has no name");
                require(one.target() != null && names.contains(one.target()), "a compilation of its platforms is for a target that is not there");
                require(Objects.equals(one.variant(), android == null ? null : android.selected()), "a compilation of its platforms is of a variant that is not selected");
                require(known.putIfAbsent(new CompilationName(one.name(), one.target(), one.variant()), one) == null, "a compilation of its platforms is there twice");
                require("java".equals(one.language()) || "kotlin".equals(one.language()), "a compilation of its platforms is of an unknown language");
                require(one.sourceSets() != null && new LinkedHashSet<>(one.sourceSets()).size() == one.sourceSets().size()
                        && one.sourceSets().stream().allMatch(sets::containsKey), "a compilation of its platforms is of a source set that is not there, or of one twice");
                require(!one.sourceSets().isEmpty() || one.unplaced() != null && !one.unplaced().isBlank(), "a compilation of its platforms is of no source set, and does not say why");
                require(one.language().equals("kotlin") ? one.compiler() == null : one.kotlin() == null, "a compilation of its platforms has another language's options");
                require(one.compiler() != null || one.kotlin() != null || one.unknown() != null && !one.unknown().isBlank(),
                        "a compilation of its platforms has no options, and does not say why");
            }
            for (SourceSet set : sourceSets) {
                KotlinSet kotlin = set.kotlin();
                if (kotlin.dependsOn() != null) {
                    for (String refined : kotlin.dependsOn()) {
                        require(refined != null && sets.containsKey(refined) && !refined.equals(set.key()), "a source set of its platforms refines one that is not there, or itself");
                    }
                }
            }
            for (SourceSet set : sourceSets) {
                for (CompilationName owner : set.kotlin().owners()) {
                    Compilation own = owner == null ? null : known.get(owner);
                    require(own != null && own.language().equals("kotlin") && own.sourceSets().contains(set.key()),
                            "a source set of its platforms is the own one of what does not compile it");
                }
            }
        }

        Platforms with(List<Compilation> compiled) {
            return new Platforms(targets, sourceSets, compiled, android, problems);
        }
    }

    private static void require(boolean holds, String wrong) {
        if (!holds) {
            throw new IllegalArgumentException(wrong);
        }
    }

    /** Whether each of some reasons is of something that may have one, and that is not there. */
    private static void reasons(Map<String, String> unread, Map<String, Object> of) {
        if (unread == null) {
            return;
        }
        unread.forEach((name, why) -> require(of.containsKey(name) && of.get(name) == null && why != null && !why.isBlank(),
                "something is not known that there is not, or that is there, or for no reason"));
    }

    private static Map<String, Object> named(Object... namesAndValues) {
        Map<String, Object> named = new LinkedHashMap<>();
        for (int at = 0; at < namesAndValues.length; at += 2) {
            named.put((String) namesAndValues[at], namesAndValues[at + 1]);
        }
        return named;
    }

    /**
     * What a module's Kotlin is compiled for, by the build's own name of it ("jvm", "desktop", "wasmJs"; "android" where an
     * Android module's has none). {@code platform} is jvm, androidJvm, js, wasm or native, and {@code wasm} which of Wasm's (js or wasi).
     * The metadata of what targets share is no target.
     */
    public record Target(String name, String platform, String wasm) {
        static final Set<String> PLATFORMS = Set.of("jvm", "androidJvm", "js", "wasm", "native");
    }

    /**
     * What Kotlin has of a source set of {@link Platforms}. {@code dependsOn} are the keys of the sets it refines, those alone that it names
     * itself. {@code friends} are the sets whose internal declarations it sees, and {@code uses} the sets of other modules it is compiled
     * with by their sources, each with why where it is not known. {@code owners} are the compilations whose own set it is: with one it is read by that
     * one's settings, and with none or several {@code settings} says how it is read, and {@code unknown} what of that could not be, and why. {@code made} are the
     * files among its libraries that a task writes and may not have yet (Android's R.jar), each with that task. {@code unread} says of
     * dependsOn, friends, uses and made, each null then, and of the set's sources, outputs and generators, why the build could not say it.
     */
    public record KotlinSet(List<String> dependsOn, List<Reference> friends, List<Reference> uses, List<CompilationName> owners, KotlinCompiler settings, String unknown,
            List<Generator> made, Map<String, String> unread) {
        public KotlinSet {
            Map<String, Object> own = named("dependsOn", dependsOn, "friends", friends, "uses", uses, "made", made);
            for (Map.Entry<String, Object> one : own.entrySet()) {
                require(one.getValue() != null || unread != null && unread.containsKey(one.getKey()), "a source set of its platforms lacks something, and does not say why");
            }
            own.putAll(named("sources", null, "outputs", null, "generators", null));
            reasons(unread, own);
            require(owners != null && owners.stream().distinct().count() == owners.size(), "a source set of its platforms does not say whose own it is, or says one twice");
            require(settings != null || owners.size() == 1 || unknown != null && !unknown.isBlank(), "a source set of its platforms does not say how it is read, nor why not");
            for (List<Reference> used : List.of(friends == null ? List.<Reference>of() : friends, uses == null ? List.<Reference>of() : uses)) {
                require(used.stream().allMatch(one -> one != null && (one.unresolved() == null ? one.build() != null && one.module() != null : !one.unresolved().isBlank())),
                        "a source set of its platforms uses something, and does not say what, nor why that is not known");
            }
            if (settings != null) {
                List<String> over = new ArrayList<>();
                settings = settings.bounded(over);
                if (!over.isEmpty()) {
                    unknown = (unknown == null ? "" : unknown + "; ") + String.join("; ", over);
                }
                settings.check("a source set", unknown);
            }
        }
    }

    /**
     * An Android module's variants. {@code selected} is the one whose sets are read, and {@code selectedBy} by what: declared (it was
     * asked for), effective (the build resolved it for a module that uses this one) or inferred (the rule of the Kotlin
     * server: the shortest name, of those one with "debug" in it, of those the first). With none, {@code unselected} says why.
     * {@code asked} is who asked for what is declared, or for what is none: request (the workspace), or what the Kotlin server goes by, the
     * gradleProperty, the systemProperty or the environment. {@code absent} is whether none is selected for no variant having the name that is asked for, all
     * of them being read: not where that is no name, nor where a variant may not be known. {@code bootClasspath} is the platform's own classes, null where {@code unknown} says why they
     * are not known, and {@code sdk} the folder of the SDK, null where there is none known. {@code unread} says of pluginVersion and sdk why the build could not say it.
     */
    public record Android(String pluginVersion, List<String> variants, String selected, String selectedBy, String asked, String unselected, boolean absent, String sdk,
            List<String> bootClasspath, String unknown, Map<String, String> unread) {
        static final Set<String> ASKING = Set.of("request", "gradleProperty", "systemProperty", "environment");

        public Android {
            require(variants != null && !variants.contains(null) && variants.stream().distinct().count() == variants.size(), "an Android module does not say which variants it has");
            require(selected == null ? selectedBy == null && unselected != null && !unselected.isBlank()
                    : unselected == null && variants.contains(selected) && selectedBy != null && Set.of("declared", "effective", "inferred").contains(selectedBy),
                    "an Android module does not say which variant is selected and by what, or why none is");
            require(asked == null || ASKING.contains(asked), "an Android module's variant is asked for by what is unknown");
            require(selected == null || (asked != null) == selectedBy.equals("declared"), "an Android module's variant is declared by nobody, or asked for and not declared");
            require(!absent || selected == null && asked != null, "an Android module has no variant of a name that nobody asks for, or one is selected");
            require(bootClasspath == null ? unknown != null && !unknown.isBlank() : !bootClasspath.isEmpty() && !bootClasspath.contains(null) && unknown == null,
                    "an Android module says of its boot classpath neither what it is nor why it is not known, or both");
            reasons(unread, named("pluginVersion", pluginVersion, "sdk", sdk));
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
