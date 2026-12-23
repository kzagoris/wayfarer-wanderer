package wayfarer.gradle;

import java.io.File;
import java.io.IOException;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.nio.file.Files;
import java.nio.file.LinkOption;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.Function;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;
import org.gradle.api.Project;
import org.gradle.api.Task;
import org.gradle.api.artifacts.ArtifactCollection;
import org.gradle.api.artifacts.ArtifactView;
import org.gradle.api.artifacts.Configuration;
import org.gradle.api.artifacts.component.ComponentIdentifier;
import org.gradle.api.artifacts.component.ModuleComponentIdentifier;
import org.gradle.api.artifacts.component.ProjectComponentIdentifier;
import org.gradle.api.artifacts.result.DependencyResult;
import org.gradle.api.artifacts.result.ResolvedArtifactResult;
import org.gradle.api.artifacts.result.ResolvedComponentResult;
import org.gradle.api.artifacts.result.ResolvedVariantResult;
import org.gradle.api.artifacts.result.UnresolvedDependencyResult;
import org.gradle.api.attributes.Attribute;
import org.gradle.api.file.Directory;
import org.gradle.api.file.FileCollection;
import org.gradle.api.file.FileSystemLocation;
import org.gradle.api.file.SourceDirectorySet;
import org.gradle.api.provider.Provider;
import org.gradle.api.specs.Spec;
import org.gradle.api.tasks.SourceSet;
import org.gradle.api.tasks.SourceSetContainer;
import org.gradle.api.tasks.compile.JavaCompile;

/**
 * What a multiplatform module is compiled for, and the selected variant of an Android one: targets, Kotlin source sets with what they
 * refine and are compiled with, and their compilations. Read by the names of the plugins' getters, as {@link KotlinCompiles} reads a
 * compile task, and loaded only where one of the two plugins is applied. No task is run: a folder or an R.jar that one writes is told
 * with that task, there yet or not.
 */
final class KotlinPlatforms {
    private static final Attribute<String> ARTIFACT_TYPE = Attribute.of("artifactType", String.class);
    private static final String ANDROID = "android";
    /** The most of each that a module is read with: a build of real sources has far fewer. */
    private static final int MOST_TARGETS = 200, MOST_SETS = 2000, MOST_LIBRARIES = 20_000, MOST_FOLDERS = 5000;

    private final Project project;
    private final Problems problems = new Problems();
    private final List<Object> targets = new ArrayList<>();
    private final Map<String, Map<String, Object>> sets = new LinkedHashMap<>();
    private final List<Object> compilations = new ArrayList<>();
    private final List<Runnable> later = new ArrayList<>();
    private final SourceSetContainer java;
    /** What the module's own view of itself has read already. */
    private final List<?> plain;

    private KotlinPlatforms(Project project, List<?> plain) {
        this.project = project;
        this.plain = plain;
        this.java = project.getExtensions().findByType(SourceSetContainer.class);
    }

    /** What went wrong is told here alone ({@code problems}): it is none of the module's, whose view of itself stands without. Null for a module that has no such. */
    static Map<String, Object> of(Project project, List<?> plain) {
        KotlinPlatforms read = new KotlinPlatforms(project, plain);
        Map<String, Object> android = null;
        try {
            if (WayfarerModelBuilder.isMultiplatform(project)) {
                read.multiplatform(project.getExtensions().getByName("kotlin"));
            } else {
                AndroidVariants variants = AndroidVariants.of(project);
                if (variants == null) {
                    // A plugin of Android's that has no variants to choose among, or none that is known.
                    return null;
                }
                android = variants.told(read.problems);
                if (variants.variant() != null) {
                    read.android(variants);
                }
            }
        } catch (Exception | LinkageError failure) {
            read.problems.add("the platforms its Kotlin is compiled for could not all be read (" + KotlinCompiles.why(failure) + ")");
        }
        read.later.forEach(Runnable::run);
        read.refer();
        Map<String, Object> told = new LinkedHashMap<>();
        told.put("targets", read.targets);
        told.put("sourceSets", new ArrayList<>(read.sets.values()));
        told.put("compilations", read.compilations);
        told.put("android", android);
        told.put("problems", read.problems);
        return told;
    }

    /** Something of a set that is asked for by itself: where it cannot be had it alone is lost, and {@code unread} says by its name why. */
    private <T> T read(Map<String, Object> unread, String of, String field, T without, Reading<T> reading) {
        String why;
        try {
            return reading.read();
        } catch (KotlinCompiles.Absent older) {
            why = "this version of the plugin does not tell it";
        } catch (Exception | LinkageError failure) {
            why = "it could not be read (" + KotlinCompiles.why(failure) + ")";
        }
        unread.put(field, why);
        problems.add("the source set " + of + ": its " + field + ": " + why);
        return without;
    }

    private interface Reading<T> {
        T read() throws Exception;
    }

    /** What a build has more of than any that is known was made to have them. */
    private static void bounded(int count, int most, String what) throws KotlinCompiles.Unread {
        if (count >= most) {
            throw new KotlinCompiles.Unread("there are more than " + most + " " + what);
        }
    }

    // ---- multiplatform

    /** A compilation of a target, as the plugin has it. */
    private static final class Compiled {
        final String target;
        final String task;
        /** The set that is its own ({@code defaultSourceSet}). */
        final String own;
        final List<String> sets;
        final boolean test;
        final Configuration configuration;

        Compiled(String target, String task, String own, List<String> sets, boolean test, Configuration configuration) {
            this.target = target;
            this.task = task;
            this.own = own;
            this.sets = sets;
            this.test = test;
            this.configuration = configuration;
        }
    }

    private void multiplatform(Object kotlin) throws Exception {
        List<Compiled> compiled = new ArrayList<>();
        for (Object target : (Iterable<?>) KotlinCompiles.get(kotlin, "getTargets")) {
            String platform = name(KotlinCompiles.get(target, "getPlatformType"));
            if (platform.equals("common")) {
                // The metadata of what the others share.
                continue;
            }
            bounded(targets.size(), MOST_TARGETS, "targets");
            Object wasm = KotlinCompiles.method(target, "getWasmTargetType") == null ? null : KotlinCompiles.get(target, "getWasmTargetType");
            Map<String, Object> told = new LinkedHashMap<>();
            told.put("name", name(target));
            told.put("platform", platform);
            told.put("wasm", wasm == null ? null : wasm.toString().toLowerCase(Locale.ROOT));
            targets.add(told);
            for (Object compilation : (Iterable<?>) KotlinCompiles.get(target, "getCompilations")) {
                try {
                    bounded(compiled.size(), MOST_SETS, "compilations");
                    compiled.add(compiled(name(target), compilation));
                } catch (Exception | LinkageError failure) {
                    problems.add("a compilation of the target " + name(target) + " could not be read (" + KotlinCompiles.why(failure) + ")");
                }
            }
        }
        LibraryReading libraries = libraries(kotlin);
        List<Unresolved> lacking = new ArrayList<>();
        for (Compiled one : compiled) {
            lacking.add(unresolved(one.configuration, null));
        }
        for (Object set : (Iterable<?>) KotlinCompiles.get(kotlin, "getSourceSets")) {
            bounded(sets.size(), MOST_SETS, "source sets");
            String name = name(set);
            List<Compiled> having = new ArrayList<>();
            // What every compilation of the set lacks is lacking of the set; what one of them does, of that one's own.
            Map<String, String> lacks = null;
            for (int at = 0; at < compiled.size(); at++) {
                if (!compiled.get(at).sets.contains(name)) {
                    continue;
                }
                having.add(compiled.get(at));
                if (lacks == null) {
                    lacks = new LinkedHashMap<>(lacking.get(at).entries);
                } else {
                    lacks.keySet().retainAll(lacking.get(at).entries.keySet());
                }
            }
            multiplatformSet(set, name, having, libraries, lacks == null ? Collections.emptyMap() : lacks);
        }
        for (Compiled one : compiled) {
            if (!sets.keySet().containsAll(one.sets)) {
                problems.add("the compilation " + one.task + " has a source set that the module does not tell");
                continue;
            }
            compilation(one.task, one.target, null, one.test, one.sets, one.own);
            SourceSet beside = java == null ? null : java.findByName(one.own);
            if (beside != null && project.getTasks().getNames().contains(beside.getCompileJavaTaskName())) {
                javaCompilation(beside.getCompileJavaTaskName(), one.target, null, one.test, one.own);
            }
        }
    }

    private Compiled compiled(String target, Object compilation) throws Exception {
        String called = name(compilation);
        Configuration libraries = project.getConfigurations().findByName(String.valueOf(KotlinCompiles.get(compilation, "getCompileDependencyConfigurationName")));
        boolean test = called.equals("test") || called.endsWith("Test") && sees(compilation);
        return new Compiled(target, taskOf(compilation), name(KotlinCompiles.get(compilation, "getDefaultSourceSet")), names(KotlinCompiles.get(compilation, "getAllKotlinSourceSets")),
                test, libraries);
    }

    /** What names a set or a compilation that could not be read names nothing: it is taken out, and said. */
    private void refer() {
        Set<Object> known = new HashSet<>();
        for (Object one : compilations) {
            Map<?, ?> compilation = (Map<?, ?>) one;
            known.add(compilationName((String) compilation.get("name"), (String) compilation.get("target"), (String) compilation.get("variant")));
        }
        sets.forEach((name, set) -> {
            @SuppressWarnings("unchecked")
            Map<String, Object> kotlin = (Map<String, Object>) set.get("kotlin");
            List<?> owners = (List<?>) kotlin.get("owners"), refined = (List<?>) kotlin.get("dependsOn");
            if (owners.removeIf(owner -> !known.contains(owner)) && owners.size() != 1 && kotlin.get("settings") == null && kotlin.get("unknown") == null) {
                kotlin.put("unknown", "the source set " + name + ": the compilation it is read by could not be read");
            }
            if (refined != null && !sets.keySet().containsAll(refined)) {
                @SuppressWarnings("unchecked")
                Map<String, Object> unread = kotlin.get("unread") == null ? new LinkedHashMap<>() : (Map<String, Object>) kotlin.get("unread");
                unread.put("dependsOn", "it refines a source set that could not be read");
                kotlin.put("unread", unread);
                kotlin.put("dependsOn", null);
            }
        });
    }

    private void multiplatformSet(Object set, String name, List<Compiled> having, LibraryReading libraries, Map<String, String> lacks) {
        Map<String, Object> unread = new LinkedHashMap<>();
        SourceSet beside = java == null ? null : java.findByName(name);
        Set<File> ofJava = beside == null ? Collections.emptySet() : beside.getJava().getSrcDirs();
        Roots roots = new Roots();
        read(unread, name, "sources", null, () -> {
            roots.add((SourceDirectorySet) KotlinCompiles.get(set, "getKotlin"), folder -> ofJava.contains(folder) ? "java" : "kotlin");
            roots.add((SourceDirectorySet) KotlinCompiles.get(set, "getResources"), folder -> "resources");
            return null;
        });
        roots.unwritten(unread, name);
        Libraries told = new Libraries(lacks);
        // Only what targets share has its metadata written.
        String elsewhere = having.stream().map(one -> one.target).distinct().count() == 1 ? null : metadataElsewhere();
        if (elsewhere != null) {
            told.lacks(null, elsewhere);
            unread.put("friends", elsewhere);
            unread.put("uses", elsewhere);
        } else {
            try {
                libraries.read(set, told);
            } catch (KotlinCompiles.Absent older) {
                told.lost(unread, "this version of the Kotlin plugin does not tell the libraries of a source set");
            } catch (Exception | LinkageError failure) {
                told.lost(unread, "the Kotlin plugin could not tell all its libraries (" + KotlinCompiles.why(failure) + ")");
            }
        }
        lacks.forEach(told::lacks);
        List<Compiled> owners = having.stream().filter(one -> one.own.equals(name)).collect(Collectors.toList());
        List<Object> owning = new ArrayList<>();
        owners.forEach(one -> owning.add(compilationName(one.task, one.target, null)));
        Map<String, Object> kotlin = new LinkedHashMap<>();
        kotlin.put("dependsOn", read(unread, name, "dependsOn", null, () -> names(KotlinCompiles.get(set, "getDependsOn"))));
        kotlin.put("friends", unread.containsKey("friends") ? null : told.friends);
        kotlin.put("uses", unread.containsKey("uses") ? null : told.uses);
        kotlin.put("owners", owning);
        kotlin.put("settings", null);
        kotlin.put("unknown", null);
        kotlin.put("made", new ArrayList<>());
        if (owners.size() != 1) {
            try {
                KotlinCompiles.shared(project, KotlinCompiles.get(set, "getLanguageSettings"), name, kotlin);
            } catch (Exception | LinkageError failure) {
                kotlin.put("unknown", "the source set " + name + ": its settings could not be read (" + KotlinCompiles.why(failure) + ")");
            }
        }
        boolean test = having.isEmpty() ? name.endsWith("Test") : having.stream().allMatch(one -> one.test);
        List<String> outputs = read(unread, name, "outputs", null, () -> {
            List<String> all = new ArrayList<>();
            for (Compiled one : owners) {
                all.addAll(classes(one.task));
            }
            return all;
        });
        kotlin.put("unread", unread.isEmpty() ? null : unread);
        sets.put(name, sourceSet(name, test, roots, outputs, told.entries, kotlin));
    }

    /**
     * Why the metadata of shared sets' libraries is not asked for: the Kotlin plugin writes it below the build's {@code .kotlin} folder,
     * and an import writes nowhere that a link there leads to. Null where the folder is the build's own.
     */
    private String metadataElsewhere() {
        try {
            Object folder = project.getProviders().gradleProperty("kotlin.project.persistent.dir").getOrNull();
            Path root = project.getRootDir().toPath(), real = root.toRealPath();
            Path at = folder == null ? root.resolve(".kotlin") : root.resolve(folder.toString());
            for (Path below : Arrays.asList(at, at.resolve("metadata"), at.resolve("metadata/kotlinTransformedMetadataLibraries"))) {
                Path there = below;
                while (there != null && !Files.exists(there, LinkOption.NOFOLLOW_LINKS)) {
                    there = there.getParent();
                }
                if (there == null || !there.toRealPath().startsWith(real)) {
                    return "the build's .kotlin folder is outside it, where an import writes nothing";
                }
            }
            return null;
        } catch (IOException | RuntimeException failure) {
            return "whether the build's .kotlin folder is its own could not be told (" + KotlinCompiles.why(failure) + ")";
        }
    }

    private interface LibraryReading {
        void read(Object set, Libraries to) throws Exception;
    }

    /**
     * What the Kotlin plugin resolves for an IDE, of a set at a time, as it does for the Kotlin server and IntelliJ: of a set that targets share the
     * metadata of its libraries, which it writes below the build's {@code .kotlin} folder. It resolves no more than the set's own.
     */
    private LibraryReading libraries(Object kotlin) {
        Object[] resolver = new Object[1];
        return (set, to) -> {
            if (resolver[0] == null) {
                Class<?> type;
                try {
                    type = Class.forName("org.jetbrains.kotlin.gradle.plugin.ide.IdeMultiplatformImport", false, kotlin.getClass().getClassLoader());
                } catch (ClassNotFoundException older) {
                    throw new KotlinCompiles.Absent("IdeMultiplatformImport");
                }
                Object companion = type.getField("Companion").get(null);
                resolver[0] = companion.getClass().getMethod("instance", Project.class).invoke(companion, project);
            }
            Object found = null;
            for (Class<?> type : KotlinCompiles.types(resolver[0].getClass())) {
                for (Method method : type.getMethods()) {
                    if (found == null && Modifier.isPublic(type.getModifiers()) && method.getName().equals("resolveDependencies")
                            && method.getParameterCount() == 1 && method.getParameterTypes()[0] != String.class) {
                        found = method.invoke(resolver[0], set);
                    }
                }
            }
            if (found == null) {
                throw new KotlinCompiles.Absent("resolveDependencies");
            }
            for (Object dependency : (Iterable<?>) found) {
                to.add(dependency);
            }
        };
    }

    /** What a set is compiled with, as {@code IdeMultiplatformImport} tells it. */
    private final class Libraries {
        final List<Object> entries = new ArrayList<>();
        final List<Object> friends = new ArrayList<>();
        final List<Object> uses = new ArrayList<>();
        private final Set<String> lacking = new HashSet<>();
        /** Why the set's compilations lack what they do, in Gradle's words to the last cause: the Kotlin plugin's own have only the first. */
        private final Map<String, String> known;

        Libraries(Map<String, String> known) {
            this.known = known;
        }

        void add(Object dependency) throws Exception {
            Object coordinates = KotlinCompiles.get(dependency, "getCoordinates");
            if (KotlinCompiles.method(dependency, "getClasspath") != null) {
                if (!"KOTLIN_COMPILE".equals(KotlinCompiles.get(dependency, "getBinaryType"))) {
                    return;
                }
                for (Object file : (Iterable<?>) KotlinCompiles.get(dependency, "getClasspath")) {
                    bounded(entries.size(), MOST_LIBRARIES, "libraries");
                    entries.add(WayfarerModelBuilder.entry(((File) file).getAbsolutePath(), library(coordinates), null, null));
                }
            } else if (KotlinCompiles.method(dependency, "getCause") != null) {
                Object cause = KotlinCompiles.get(dependency, "getCause");
                String of = library(coordinates);
                lacks(of, known.containsKey(of) ? known.get(of) : cause instanceof Throwable ? why((Throwable) cause) : "the Kotlin plugin does not say why");
            } else if (KotlinCompiles.method(dependency, "getType") != null) {
                String type = String.valueOf(KotlinCompiles.get(dependency, "getType"));
                if (type.equals("DependsOn")) {
                    // Those the set names itself are its edges.
                    return;
                }
                String set = KotlinCompiles.method(coordinates, "getSourceSetName") == null ? null : (String) KotlinCompiles.get(coordinates, "getSourceSetName");
                String path = String.valueOf(KotlinCompiles.get(coordinates, "getProjectPath"));
                String build = KotlinCompiles.method(coordinates, "getBuildPath") == null ? null : (String) KotlinCompiles.get(coordinates, "getBuildPath");
                (type.equals("Friend") ? friends : uses).add(reference(build, path, set, build == null ? "the Kotlin plugin does not say which build " + path + " is in"
                        : set == null ? "the Kotlin plugin does not say which source set of " + path + " it is" : null, null));
            } else {
                lacks(null, "the Kotlin plugin tells of it in a way that is not known");
            }
        }

        /** What was told before it went wrong stands; which sets it is a friend of may be more. */
        void lost(Map<String, Object> unread, String why) {
            lacks(null, why);
            unread.put("friends", why);
            unread.put("uses", why);
        }

        void lacks(String coordinates, String why) {
            if (lacking.add(coordinates == null ? why : coordinates)) {
                entries.add(WayfarerModelBuilder.entry(null, coordinates, null, reference(null, null, null, why, null)));
                problems.add(coordinates == null ? why : coordinates + ": " + why);
            }
        }
    }

    /** group:artifact:version, and the source set of the library's that a metadata klib is of, where a classifier would be. */
    private static String library(Object coordinates) throws Exception {
        if (coordinates == null) {
            return null;
        }
        Object version = KotlinCompiles.get(coordinates, "getVersion"), set = KotlinCompiles.get(coordinates, "getSourceSetName");
        return KotlinCompiles.get(coordinates, "getGroup") + ":" + KotlinCompiles.get(coordinates, "getModule") + (version == null ? "" : ":" + version) + (set == null ? "" : ":" + set);
    }

    // ---- Android

    private void android(AndroidVariants variants) throws Exception {
        Map<String, Object> target = new LinkedHashMap<>();
        target.put("name", ANDROID);
        target.put("platform", "androidJvm");
        target.put("wasm", null);
        targets.add(target);
        Object kotlin = project.getExtensions().findByName("kotlin");
        Object of = kotlin == null || KotlinCompiles.method(kotlin, "getTarget") == null ? null : KotlinCompiles.get(kotlin, "getTarget");
        Map<String, Object> compiled = new LinkedHashMap<>();
        if (of != null) {
            for (Object compilation : (Iterable<?>) KotlinCompiles.get(of, "getCompilations")) {
                bounded(compiled.size(), 10 * MOST_SETS, "compilations");
                compiled.put(name(compilation), compilation);
            }
        }
        Object main = variants.variant();
        component(main, variants.selected(), false, compiled);
        for (Object nested : (Iterable<?>) KotlinCompiles.get(main, "getNestedComponents")) {
            boolean fixtures = KotlinCompiles.types(nested.getClass()).stream().anyMatch(type -> type.getName().equals("com.android.build.api.variant.TestFixtures"));
            String name = name(nested);
            try {
                component(nested, variants.selected(), !fixtures, compiled);
            } catch (Exception | LinkageError failure) {
                sets.remove(name);
                compilations.removeIf(one -> ((Map<?, ?>) one).get("sourceSets").equals(Collections.singletonList(name)));
                problems.add("the source set " + name + " could not be read (" + KotlinCompiles.why(failure) + ")");
            }
        }
    }

    private void component(Object component, String variant, boolean test, Map<String, Object> compiled) throws Exception {
        String name = name(component);
        Map<String, Object> unread = new LinkedHashMap<>();
        Roots roots = new Roots();
        List<Object> entries = new ArrayList<>(), made = new ArrayList<>();
        read(unread, name, "sources", null, () -> {
            Object sources = KotlinCompiles.get(component, "getSources");
            for (String[] kind : new String[][] {{"getJava", "java"}, {"getKotlin", "kotlin"}, {"getResources", "resources"}}) {
                Object folders = KotlinCompiles.get(sources, kind[0]);
                if (folders != null) {
                    roots.add(project.files(KotlinCompiles.get(folders, "getAll")), folder -> kind[1]);
                }
            }
            return null;
        });
        roots.unwritten(unread, name);
        // The classes of the resources, which the plugin compiles against as a file and tells of no library.
        read(unread, name, "made", null, () -> {
            // An application's are linked, and a library's own only listed: another task writes them.
            for (String links : new String[] {taskName(component, "process", "Resources"), taskName(component, "generate", "RFile")}) {
                Task link = project.getTasks().getNames().contains(links) ? project.getTasks().getByName(links) : null;
                Object jar = link == null || KotlinCompiles.method(link, "getRClassOutputJar") == null ? null : ((Provider<?>) KotlinCompiles.get(link, "getRClassOutputJar")).getOrNull();
                if (jar != null) {
                    String path = ((FileSystemLocation) jar).getAsFile().getAbsolutePath();
                    entries.add(WayfarerModelBuilder.entry(path, null, null, null));
                    made.add(generator(path, Collections.singletonList(WayfarerModelBuilder.taskPath(project, links))));
                    break;
                }
            }
            return null;
        });
        Configuration configuration = (Configuration) KotlinCompiles.get(component, "getCompileConfiguration");
        androidLibraries(configuration, entries);
        Object compilation = compiled.get(name);
        String task = compilation == null ? null : taskOf(compilation);
        List<Object> friends = new ArrayList<>();
        if (compilation != null) {
            read(unread, name, "friends", null, () -> {
                for (String friend : associated(compilation)) {
                    friends.add(reference(WayfarerModelBuilder.buildPath(project), project.getPath(), friend, null, null));
                }
                return null;
            });
        }
        Map<String, Object> kotlin = new LinkedHashMap<>();
        kotlin.put("dependsOn", Collections.emptyList());
        kotlin.put("friends", unread.containsKey("friends") ? null : friends);
        kotlin.put("uses", Collections.emptyList());
        kotlin.put("owners", new ArrayList<>(task == null ? Collections.emptyList() : Collections.singletonList(compilationName(task, ANDROID, variant))));
        kotlin.put("settings", null);
        kotlin.put("unknown", task == null ? "the source set " + name + ": the Kotlin plugin tells no compilation of it" : null);
        kotlin.put("made", unread.containsKey("made") ? null : made);
        String javac = taskName(component, "compile", "JavaWithJavac");
        boolean java = project.getTasks().getNames().contains(javac);
        List<String> outputs = read(unread, name, "outputs", null, () -> {
            List<String> all = new ArrayList<>(task == null ? Collections.emptyList() : classes(task));
            all.addAll(java ? classes(javac) : Collections.emptyList());
            return all;
        });
        kotlin.put("unread", unread.isEmpty() ? null : unread);
        if (java) {
            javaCompilation(javac, ANDROID, variant, test, name);
        }
        sets.put(name, sourceSet(name, test, roots, outputs, entries, kotlin));
        if (task != null) {
            compilation(task, ANDROID, variant, test, Collections.singletonList(name), name);
            Object settings = ((Map<?, ?>) compilations.get(compilations.size() - 1)).get("kotlin");
            read(unread, name, "friends", null, () -> {
                befriend((Map<?, ?>) settings, configuration, entries, friends);
                return null;
            });
            kotlin.put("friends", unread.containsKey("friends") ? null : friends);
            kotlin.put("unread", unread.isEmpty() ? null : unread);
        }
    }

    /**
     * Whose classes the friends of a compile are: Android's plugin gives the files alone, and associates no compilation with another. Each is
     * the set that the same file is of on the classpath, and that set's internals are then seen. A library's own classes are there as
     * the jar an IDE is given and as the one its compile task is, both of them what Gradle resolves.
     */
    @SuppressWarnings("unchecked")
    private void befriend(Map<?, ?> settings, Configuration configuration, List<Object> entries, List<Object> friends) {
        List<?> given = settings == null || settings.get("friends") == null ? Collections.emptyList() : (List<?>) settings.get("friends");
        List<Object> known = new ArrayList<>(entries);
        if (!given.isEmpty()) {
            Map<ComponentIdentifier, ResolvedComponentResult> components = components(configuration);
            for (ResolvedArtifactResult artifact : view(configuration, "android-classes-jar", ProjectComponentIdentifier.class::isInstance).getArtifacts().getArtifacts()) {
                ProjectComponentIdentifier id = (ProjectComponentIdentifier) artifact.getId().getComponentIdentifier();
                known.add(projectEntry(id, components.get(id), artifact, artifact.getFile().getAbsoluteFile()));
            }
        }
        for (Object friend : given) {
            // One file may be on it for two modules, or two compilations of one: then nothing tells whose it is.
            Map<Object, Map<?, ?>> of = new LinkedHashMap<>();
            for (Object entry : known) {
                Map<?, ?> target = (Map<?, ?>) ((Map<?, ?>) entry).get("target");
                if (target != null && target.get("sourceSet") != null && ((Map<?, ?>) friend).get("path").equals(((Map<?, ?>) entry).get("path"))) {
                    of.putIfAbsent(identity(target), target);
                }
            }
            if (of.isEmpty()) {
                continue;
            }
            Map<?, ?> target = of.size() == 1 ? of.values().iterator().next() : reference(null, null, null, "it may be of more than one: "
                    + of.values().stream().map(one -> one.get("module") + ":" + one.get("sourceSet")).collect(Collectors.joining(", ")), null);
            ((Map<String, Object>) friend).put("target", target);
            if (friends.stream().noneMatch(one -> identity((Map<?, ?>) one).equals(identity(target)))) {
                friends.add(target);
            }
        }
    }

    /** Which set of which build's module: what an association names has no compilation with it, and is the same set's. */
    private static Object identity(Map<?, ?> target) {
        return Arrays.asList(target.get("build"), target.get("module"), target.get("sourceSet"), target.get("unresolved"));
    }

    /** The plugin's name for a component's task: process, freeDebug and Resources make processFreeDebugResources. */
    private static String taskName(Object component, String verb, String what) throws Exception {
        return verb + capital(name(component)) + what;
    }

    private static String capital(String name) {
        return name.substring(0, 1).toUpperCase(Locale.ROOT) + name.substring(1);
    }

    private static Map<ComponentIdentifier, ResolvedComponentResult> components(Configuration configuration) {
        Map<ComponentIdentifier, ResolvedComponentResult> components = new LinkedHashMap<>();
        for (ResolvedComponentResult component : configuration.getIncoming().getResolutionResult().getAllComponents()) {
            components.put(component.getId(), component);
        }
        return components;
    }

    /** An archive of Android's by the classes in it, as Kotlin is given it. */
    private void androidLibraries(Configuration configuration, List<Object> entries) {
        String lost = null;
        try {
            resolved(configuration, entries);
        } catch (RuntimeException | LinkageError failure) {
            lost = "its libraries could not be asked (" + KotlinCompiles.why(failure) + ")";
        }
        Unresolved lacking = unresolved(configuration, "jar");
        if (lost != null && lacking.entries.isEmpty()) {
            lacking.entries.put(lost, lost);
        }
        lacking.entries.forEach((coordinates, why) -> {
            boolean named = !coordinates.equals(why);
            entries.add(WayfarerModelBuilder.entry(null, named ? coordinates : null, null, reference(null, null, null, why, null)));
            problems.add(named ? coordinates + ": " + why : why);
        });
    }

    private void resolved(Configuration configuration, List<Object> entries) {
        ArtifactCollection found = view(configuration, "jar").getArtifacts();
        Map<ComponentIdentifier, ResolvedComponentResult> components = components(configuration);
        for (ResolvedArtifactResult artifact : found.getArtifacts()) {
            if (entries.size() >= MOST_LIBRARIES) {
                String why = "there are more than " + MOST_LIBRARIES + " libraries";
                entries.add(WayfarerModelBuilder.entry(null, null, null, reference(null, null, null, why, null)));
                problems.add(why);
                break;
            }
            ComponentIdentifier id = artifact.getId().getComponentIdentifier();
            File file = artifact.getFile().getAbsoluteFile();
            if (id instanceof ProjectComponentIdentifier) {
                entries.add(projectEntry((ProjectComponentIdentifier) id, components.get(id), artifact, file));
            } else {
                entries.add(WayfarerModelBuilder.entry(file.getPath(), id instanceof ModuleComponentIdentifier
                        ? WayfarerModelBuilder.coordinates((ModuleComponentIdentifier) id, file) : null, null, null));
            }
        }
    }

    private Map<String, Object> projectEntry(ProjectComponentIdentifier id, ResolvedComponentResult component, ResolvedArtifactResult artifact, File file) {
        String build = WayfarerModelBuilder.buildPath(project), theirs = WayfarerModelBuilder.buildPath(id);
        Project other = build.equals(theirs) ? project.findProject(id.getProjectPath()) : null;
        if (other == null || !WayfarerModelBuilder.hasPlatforms(other)) {
            WayfarerModelBuilder.Used used = WayfarerModelBuilder.used(project, build, id, artifact, file, false);
            return WayfarerModelBuilder.entry(file.getPath(), null, used.id + ":" + used.set, used.target());
        }
        Made made = madeBy(other, component, artifact);
        return WayfarerModelBuilder.entry(file.getPath(), null, WayfarerModelBuilder.id(other) + (made.set == null ? "" : ":" + made.set), reference(theirs, id.getProjectPath(), made.set,
                made.set == null ? "what of " + id.getDisplayName() + " " + file.getName() + " is made of is not known: " + made.why : null, made.compilation));
    }

    // ---- which compilation of another module made what is used

    /** The compilation that made what is used and the set that is its own, or why that is not known. */
    static final class Made {
        final Map<String, Object> compilation;
        final String set;
        final String why;

        Made(Map<String, Object> compilation, String set, String why) {
            this.compilation = compilation;
            this.set = set;
            this.why = why;
        }
    }

    /** Which compilation of {@code other} made what a configuration has of it, by the variant Gradle chose there. */
    static Made madeBy(Project other, Configuration configuration, ResolvedArtifactResult artifact) {
        try {
            for (ResolvedComponentResult one : configuration.getIncoming().getResolutionResult().getAllComponents()) {
                if (one.getId().equals(artifact.getId().getComponentIdentifier())) {
                    return madeBy(other, one, artifact);
                }
            }
            return new Made(null, null, "Gradle does not tell what it resolved");
        } catch (RuntimeException | LinkageError failure) {
            return new Made(null, null, "it could not be asked (" + KotlinCompiles.why(failure) + ")");
        }
    }

    private static Made madeBy(Project other, ResolvedComponentResult component, ResolvedArtifactResult artifact) {
        List<ResolvedVariantResult> resolved = component == null ? Collections.emptyList() : ResolvedVariants.of(component, artifact);
        if (resolved.size() != 1) {
            return new Made(null, null, resolved.isEmpty() ? "Gradle does not tell which variant it is of" : "it may be of more than one variant that Gradle resolved");
        }
        try {
            Map<Object, Made> found = new LinkedHashMap<>();
            if (WayfarerModelBuilder.isMultiplatform(other)) {
                for (Object target : (Iterable<?>) KotlinCompiles.get(other.getExtensions().getByName("kotlin"), "getTargets")) {
                    // Two targets may be for the JVM: by what each gives, never by what it or its jar is called.
                    if (!gives(other, KotlinCompiles.get(target, "getApiElementsConfigurationName"), resolved.get(0))
                            && !gives(other, KotlinCompiles.get(target, "getRuntimeElementsConfigurationName"), resolved.get(0))) {
                        continue;
                    }
                    for (Object compilation : (Iterable<?>) KotlinCompiles.get(target, "getCompilations")) {
                        if (name(compilation).equals("main")) {
                            Map<String, Object> made = compilationName(taskOf(compilation), name(target), null);
                            found.put(made, new Made(made, name(KotlinCompiles.get(compilation, "getDefaultSourceSet")), null));
                        }
                    }
                }
            } else {
                AndroidVariants android = AndroidVariants.of(other);
                for (String part : android == null ? new String[0] : new String[] {"", "TestFixtures"}) {
                    String variant = android.variantOf(resolved.get(0), part);
                    if (variant != null) {
                        Map<String, Object> made = compilationName("compile" + capital(variant + part) + "Kotlin", ANDROID, variant);
                        found.put(made, new Made(made, variant + part, null));
                    }
                }
            }
            return found.size() == 1 ? found.values().iterator().next()
                    : new Made(null, null, found.isEmpty() ? "none of the module's compilations is known to give it" : "more than one of the module's compilations gives such");
        } catch (Exception | LinkageError failure) {
            return new Made(null, null, "it could not be read (" + KotlinCompiles.why(failure) + ")");
        }
    }

    private static boolean gives(Project other, Object configuration, ResolvedVariantResult resolved) {
        Configuration given = configuration == null ? null : other.getConfigurations().findByName(configuration.toString());
        return given != null && ResolvedVariants.isOf(resolved, other, given);
    }

    // ---- of both

    /** What a configuration names and has no file for: by the coordinates asked for, or where only its file is not there by why. */
    private static final class Unresolved {
        final Map<String, String> entries = new LinkedHashMap<>();
    }

    private static ArtifactView view(Configuration configuration, String type) {
        return view(configuration, type, component -> true);
    }

    private static ArtifactView view(Configuration configuration, String type, Spec<ComponentIdentifier> of) {
        return configuration.getIncoming().artifactView(view -> {
            view.setLenient(true);
            view.componentFilter(of);
            if (type != null) {
                view.attributes(attributes -> attributes.attribute(ARTIFACT_TYPE, type));
            }
        });
    }

    private static Unresolved unresolved(Configuration configuration, String type) {
        Unresolved lacking = new Unresolved();
        if (configuration == null) {
            return lacking;
        }
        try {
            for (DependencyResult dependency : configuration.getIncoming().getResolutionResult().getAllDependencies()) {
                if (dependency instanceof UnresolvedDependencyResult) {
                    UnresolvedDependencyResult one = (UnresolvedDependencyResult) dependency;
                    lacking.entries.putIfAbsent(one.getAttempted().getDisplayName(), why(one.getFailure()));
                }
            }
            for (Throwable failure : view(configuration, type).getArtifacts().getFailures()) {
                // Of a module that is told already it says so again, by its coordinates.
                String said = said(failure);
                if (lacking.entries.keySet().stream().noneMatch(said::contains)) {
                    String why = why(failure);
                    lacking.entries.putIfAbsent(why, why);
                }
            }
        } catch (RuntimeException failure) {
            String why = "its libraries could not be resolved: " + why(failure);
            lacking.entries.put(why, why);
        }
        return lacking;
    }

    private static final Pattern STATUS = Pattern.compile("[Rr]eceived status code (\\d{3})");
    private static final Pattern ADDRESS = Pattern.compile("https?://[^\\s'\"]+");

    /** Why a library could not be had, by the kind of thing Gradle says and never in its words: they may have anything of the build's in them. */
    private static String why(Throwable failure) {
        String said = said(failure);
        Matcher status = STATUS.matcher(said), address = ADDRESS.matcher(said);
        String from = address.find() ? " (" + Redaction.message(address.group()) + ")" : "";
        if (said.contains("available for offline mode") || said.contains("in offline mode")) {
            return "it is not in Gradle's cache, and the build is offline";
        } else if (status.find()) {
            return "its repository answered " + status.group(1) + from;
        } else if (said.contains("Could not find ")) {
            return "no repository of the build has it";
        } else if (said.contains("No matching variant") || said.contains("No variants of ") || said.contains("Unable to find a matching variant")) {
            return "it has no variant that fits";
        } else if (said.contains("Cannot choose between") || said.contains("ambigu")) {
            return "more than one variant of it fits";
        } else if (said.contains("conflict")) {
            return "its versions, or what provides it, conflict";
        } else if (said.contains("Could not GET") || said.contains("Could not HEAD") || said.contains("Unable to load")) {
            return "its repository could not be reached" + from;
        }
        Throwable last = failure;
        while (last.getCause() != null && last.getCause() != last) {
            last = last.getCause();
        }
        return "it could not be resolved (" + last.getClass().getSimpleName() + ")";
    }

    /** All that a failure and its causes say, to be looked through and not told. */
    private static String said(Throwable failure) {
        StringBuilder said = new StringBuilder();
        int causes = 0;
        for (Throwable cause = failure; cause != null && causes < 20; cause = cause.getCause(), causes++) {
            String message = String.valueOf(cause.getMessage());
            said.append(message, 0, Math.min(message.length(), 4000)).append('\n');
        }
        return said.toString();
    }

    /** The folders of a set, each once, and the tasks that write them. */
    private final class Roots {
        final List<Object> sources = new ArrayList<>();
        final List<Object> generators = new ArrayList<>();
        private final Set<File> seen = new HashSet<>();
        private String unwritten;

        /** Says where it could not be told which tasks write the folders. */
        void unwritten(Map<String, Object> unread, String of) {
            if (unwritten != null) {
                unread.put("generators", unwritten);
                problems.add("the source set " + of + ": its generators: " + unwritten);
            }
        }

        void add(SourceDirectorySet folders, Function<File, String> kind) throws KotlinCompiles.Unread {
            add(folders.getSrcDirs(), folders, kind);
        }

        void add(FileCollection folders, Function<File, String> kind) throws KotlinCompiles.Unread {
            add(folders.getFiles(), folders, kind);
        }

        private void add(Collection<File> folders, FileCollection of, Function<File, String> kind) throws KotlinCompiles.Unread {
            Map<Task, Set<File>> writes = new LinkedHashMap<>();
            try {
                for (Task task : of.getBuildDependencies().getDependencies(null)) {
                    // Not as the plain model asks: one whose outputs are not to be had writes something, and may write one of these.
                    writes.put(task, task.getOutputs().getFiles().getFiles());
                }
            } catch (RuntimeException | LinkageError failure) {
                unwritten = "which tasks write its folders could not all be read (" + KotlinCompiles.why(failure) + ")";
            }
            File buildDir = project.getLayout().getBuildDirectory().get().getAsFile();
            for (File folder : folders) {
                File absolute = folder.getAbsoluteFile();
                if (seen.contains(absolute)) {
                    continue;
                }
                bounded(sources.size(), MOST_FOLDERS, "folders");
                WayfarerModelBuilder.addRoot(sources, seen, absolute, kind.apply(folder), buildDir);
                List<String> producers = new ArrayList<>();
                writes.forEach((task, outputs) -> {
                    if (outputs.stream().map(File::toPath).anyMatch(output -> output.startsWith(absolute.toPath()) || absolute.toPath().startsWith(output))) {
                        producers.add(WayfarerModelBuilder.taskPath(task.getProject(), task.getName()));
                    }
                });
                if (!producers.isEmpty()) {
                    Collections.sort(producers);
                    generators.add(generator(absolute.getPath(), producers));
                    asGenerated(sources.get(sources.size() - 1));
                }
            }
        }
    }

    /** Generated is what a task writes, wherever it is. */
    @SuppressWarnings("unchecked")
    private static void asGenerated(Object root) {
        ((Map<String, Object>) root).put("generated", true);
    }

    private static Map<String, Object> generator(String path, List<String> producers) {
        Map<String, Object> generator = new LinkedHashMap<>();
        generator.put("path", path);
        generator.put("producers", producers);
        return generator;
    }

    private Map<String, Object> sourceSet(String name, boolean test, Roots roots, List<String> outputs, List<Object> entries, Map<String, Object> kotlin) {
        Map<String, Object> set = new LinkedHashMap<>();
        set.put("id", WayfarerModelBuilder.id(project) + ":" + name);
        set.put("key", name);
        set.put("name", name);
        set.put("test", test);
        set.put("sources", roots.sources);
        set.put("outputs", outputs);
        set.put("dependencyModules", Collections.singletonMap("compile", entries));
        set.put("compiler", null);
        set.put("jdk", null);
        set.put("languages", Collections.emptyList());
        set.put("generators", roots.generators);
        set.put("compile", null);
        set.put("kotlin", kotlin);
        return set;
    }

    /** {@code own} is the set that is its own: what Java is compiled beside it is that one's. */
    private void compilation(String task, String target, String variant, boolean test, List<String> of, String own) {
        Map<String, Object> result = WayfarerModelBuilder.compilation(task, "kotlin", test, WayfarerModelBuilder.selector(project, task));
        result.put("target", target);
        result.put("variant", variant);
        result.put("sourceSets", of);
        compilations.add(result);
        String path = WayfarerModelBuilder.taskPath(project, task);
        try {
            List<String> written = new ArrayList<>();
            for (String set : of) {
                for (Object generator : (List<?>) sets.get(set).get("generators")) {
                    written.add((String) ((Map<?, ?>) generator).get("path"));
                }
            }
            KotlinCompiles.read(project, project.getTasks().getByName(task), read -> read.generated(project, written, "kapt" + task.substring("compile".length())),
                    () -> javaOutputs(variant, own), path, result, problems, later);
        } catch (RuntimeException | LinkageError wrong) {
            result.put("unknown", "task " + path + ": its configuration failed (" + KotlinCompiles.why(wrong) + ")");
            problems.add((String) result.get("unknown"));
        }
        later.add(() -> {
            // After the settings beside it, as those say anew what is not known.
            String lost;
            try {
                result.put("outputs", classes(task));
                return;
            } catch (KotlinCompiles.Absent older) {
                lost = "this version of the plugin does not tell it";
            } catch (Exception | LinkageError failure) {
                lost = "it could not be read (" + KotlinCompiles.why(failure) + ")";
            }
            result.put("outputs", null);
            result.put("unknown", (result.get("unknown") == null ? "" : result.get("unknown") + "; ") + "task " + path + ": its output folder: " + lost);
            problems.add("task " + path + ": its output folder: " + lost);
        });
    }

    /** Where the Java of a compile's own set goes; null for one that has none beside it. */
    private List<String> javaOutputs(String variant, String own) throws Exception {
        String javac = variant != null ? "compile" + capital(own) + "JavaWithJavac" : null;
        SourceSet beside = variant != null || java == null ? null : java.findByName(own);
        javac = beside != null ? beside.getCompileJavaTaskName() : javac;
        List<String> classes = javac == null || !project.getTasks().getNames().contains(javac) ? Collections.emptyList() : classes(javac);
        return classes.isEmpty() ? null : classes;
    }

    /** The Java compiled beside a set's Kotlin, told as any task that is no set's own, but for the set it is of. */
    private void javaCompilation(String task, String target, String variant, boolean test, String of) {
        Map<String, Object> result = null;
        for (Object one : plain) {
            // One that no set of Java's owns was read as this would. Android's plugin looks for its SDK each time a Java compile's arguments are asked for.
            if (task.equals(((Map<?, ?>) one).get("name")) && "java".equals(((Map<?, ?>) one).get("language")) && Boolean.TRUE.equals(((Map<?, ?>) one).get("observed"))) {
                result = new LinkedHashMap<>();
                for (Map.Entry<?, ?> field : ((Map<?, ?>) one).entrySet()) {
                    result.put((String) field.getKey(), field.getValue());
                }
                result.put("test", test);
            }
        }
        if (result == null) {
            result = WayfarerModelBuilder.javaCompilation(project, task, null, null, java, test, problems);
        }
        result.put("target", target);
        result.put("variant", variant);
        result.put("sourceSets", Collections.singletonList(of));
        result.put("unplaced", null);
        result.put("observed", false);
        compilations.add(result);
    }

    /** Where a compile task writes its classes; none for one that has no such folder set. */
    private List<String> classes(String name) throws Exception {
        if (!project.getTasks().getNames().contains(name)) {
            throw new KotlinCompiles.Unread("there is no task " + name);
        }
        Object folder = ((Provider<?>) KotlinCompiles.get(project.getTasks().getByName(name), "getDestinationDirectory")).getOrNull();
        return folder instanceof Directory ? Collections.singletonList(((Directory) folder).getAsFile().getAbsolutePath()) : Collections.emptyList();
    }

    private static Map<String, Object> compilationName(String task, String target, String variant) {
        Map<String, Object> name = new LinkedHashMap<>();
        name.put("name", task);
        name.put("target", target);
        name.put("variant", variant);
        return name;
    }

    private static Map<String, Object> reference(String build, String module, String set, String unresolved, Map<String, Object> compilation) {
        Map<String, Object> reference = new LinkedHashMap<>();
        reference.put("build", unresolved == null ? build : null);
        reference.put("module", unresolved == null ? module : null);
        reference.put("sourceSet", unresolved == null ? set : null);
        reference.put("unresolved", unresolved);
        reference.put("compilation", compilation);
        return reference;
    }

    private static String taskOf(Object compilation) throws Exception {
        return KotlinCompiles.method(compilation, "getCompileTaskProvider") != null ? name(KotlinCompiles.get(compilation, "getCompileTaskProvider"))
                : String.valueOf(KotlinCompiles.get(compilation, "getCompileKotlinTaskName"));
    }

    /** The compilations of the same target whose internal declarations one sees: it is a Kotlin compile's own word for what a test is given. */
    private static List<String> associated(Object compilation) throws Exception {
        for (String getter : Arrays.asList("getAllAssociatedCompilations", "getAssociatedCompilations", "getAssociateWith", "getAssociatedWith")) {
            if (KotlinCompiles.method(compilation, getter) != null) {
                return names(KotlinCompiles.get(compilation, getter));
            }
        }
        throw new KotlinCompiles.Absent("getAllAssociatedCompilations");
    }

    /** Whether a compilation that is called a test sees another's internals; one of a plugin that does not tell is taken at its word. */
    private static boolean sees(Object compilation) {
        try {
            return !associated(compilation).isEmpty();
        } catch (Exception | LinkageError untold) {
            return true;
        }
    }

    private static String name(Object named) throws Exception {
        return String.valueOf(KotlinCompiles.get(named, "getName"));
    }

    private static List<String> names(Object named) throws Exception {
        Set<String> names = new LinkedHashSet<>();
        for (Object one : (Iterable<?>) named) {
            names.add(name(one));
        }
        return new ArrayList<>(names);
    }
}
