package wayfarer.gradle;

import java.io.File;
import java.io.IOException;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.function.Supplier;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.gradle.api.JavaVersion;
import org.gradle.api.Project;
import org.gradle.api.Task;
import org.gradle.api.artifacts.ArtifactCollection;
import org.gradle.api.artifacts.Configuration;
import org.gradle.api.artifacts.component.ComponentIdentifier;
import org.gradle.api.artifacts.component.ModuleComponentIdentifier;
import org.gradle.api.artifacts.component.ProjectComponentIdentifier;
import org.gradle.api.artifacts.result.ResolvedArtifactResult;
import org.gradle.api.capabilities.Capability;
import org.gradle.api.file.Directory;
import org.gradle.api.file.FileVisitDetails;
import org.gradle.api.file.FileCollection;
import org.gradle.api.file.SourceDirectorySet;
import org.gradle.api.internal.file.FileCollectionInternal;
import org.gradle.api.internal.file.FileCollectionStructureVisitor;
import org.gradle.api.internal.file.FileTreeInternal;
import org.gradle.api.internal.file.collections.FileSystemMirroringFileTree;
import org.gradle.api.invocation.Gradle;
import org.gradle.api.plugins.JavaApplication;
import org.gradle.api.plugins.JavaPluginExtension;
import org.gradle.api.provider.Property;
import org.gradle.api.provider.Provider;
import org.gradle.api.tasks.SourceSet;
import org.gradle.api.tasks.SourceSetContainer;
import org.gradle.api.tasks.compile.CompileOptions;
import org.gradle.api.tasks.compile.JavaCompile;
import org.gradle.api.tasks.testing.Test;
import org.gradle.api.tasks.util.PatternSet;
import org.gradle.jvm.toolchain.JavaCompiler;
import org.gradle.jvm.toolchain.JavaToolchainService;
import org.gradle.jvm.toolchain.JavaToolchainSpec;
import org.gradle.tooling.provider.model.ToolingModelBuilder;

/**
 * Builds Wayfarer's model of one Gradle project, as the build itself evaluates it: its source sets with every root
 * they declare (Kotlin's and generated ones included), outputs and ordered compile and runtime classpaths (another
 * source set's outputs named as such, libraries by their coordinates), what its compile tasks compile and how, its toolchain,
 * tasks and configured mains.
 * Only API present since Gradle 8.0 is used. A dependency that does not resolve, a toolchain that is not installed or a task
 * whose own configuration fails becomes the project's problem while the rest of its model stands.
 */
public final class WayfarerModelBuilder implements ToolingModelBuilder {
    private static final Set<String> TASK_GROUPS = new HashSet<>(Arrays.asList("application", "build", "verification"));
    private static final Set<String> TASK_NAMES = new HashSet<>(Arrays.asList("run", "bootRun"));

    @Override
    public boolean canBuild(String modelName) {
        return modelName.equals(WayfarerModel.class.getName());
    }

    @Override
    public Object buildAll(String modelName, Project project) {
        return new DefaultWayfarerModel(Json.write(target(project)));
    }

    private static Map<String, Object> target(Project project) {
        List<String> problems = new ArrayList<>();
        Map<String, Object> target = new LinkedHashMap<>();
        target.put("id", id(project));
        target.put("build", buildPath(project));
        target.put("buildRoot", project.getRootDir().getAbsolutePath());
        target.put("path", project.getPath());
        target.put("displayName", project.getName());
        target.put("baseDirectory", project.getProjectDir().getAbsolutePath());
        boolean kotlin = project.getPluginManager().hasPlugin("org.jetbrains.kotlin.jvm");
        target.put("languageIds", kotlin ? Arrays.asList("java", "kotlin") : Collections.singletonList("java"));
        JavaPluginExtension java = project.getExtensions().findByType(JavaPluginExtension.class);
        Map<String, String> compiles = javaCompiles(project, problems);
        Map<String, Object> compileJvm = new LinkedHashMap<>();
        Map<String, Object> runJvm = new LinkedHashMap<>();
        toolchain(project, java, compileJvm, runJvm, problems);
        target.put("jvmBuildTarget", java == null ? null : compileJvm);
        target.put("runEnvironment", java == null ? null : runJvm);
        SourceSetContainer sets = project.getExtensions().findByType(SourceSetContainer.class);
        List<Object> sourceSets = new ArrayList<>();
        List<Object> compilations = new ArrayList<>();
        List<Runnable> later = new ArrayList<>();
        if (sets != null) {
            Set<File> testClasses = testClasses(project, problems);
            Set<String> tests = new HashSet<>();
            for (SourceSet set : sets) {
                Map<String, Object> made = sourceSet(project, set, sets, testClasses, kotlin, problems);
                boolean test = Boolean.TRUE.equals(made.get("test"));
                if (test) {
                    tests.add(set.getName());
                }
                String own = set.getCompileJavaTaskName();
                if (compiles.containsKey(own)) {
                    made.put("compile", own);
                    compilations.add(javaCompilation(project, own, compiles.remove(own), set, sets, test, problems));
                }
                Object kotlinCompilation = kotlinCompilation(project, set, kotlin, test, problems, later);
                if (kotlinCompilation != null) {
                    compilations.add(kotlinCompilation);
                }
                sourceSets.add(made);
            }
            for (Map.Entry<String, String> compile : compiles.entrySet()) {
                Map<String, Object> other = javaCompilation(project, compile.getKey(), compile.getValue(), null, sets, false, problems);
                other.put("test", ((List<?>) other.get("sourceSets")).stream().anyMatch(tests::contains));
                compilations.add(other);
            }
        }
        target.put("sourceSets", sourceSets);
        target.put("compilations", compilations);
        target.put("tasks", tasks(project, problems));
        // Every task has been made for that, and what these ask of one makes none.
        later.forEach(Runnable::run);
        target.put("platforms", hasPlatforms(project) ? KotlinPlatforms.of(project, compilations) : null);
        target.put("mainClasses", mains(project));
        target.put("activeProfiles", Collections.emptyList());
        target.put("absentLibraries", Collections.emptyList());
        target.put("problem", problems.isEmpty() ? null : String.join("; ", new LinkedHashSet<>(problems)));
        target.put("buildFiles", Collections.singletonList(project.getBuildFile().getAbsolutePath()));
        // Where the SDK is, and which variant the build asks for, which nothing but the platforms goes by.
        target.put("platformFiles", !isAndroid(project) ? Collections.emptyList() : Arrays.asList(new File(project.getRootDir(), "local.properties").getAbsolutePath(),
                new File(project.getRootDir(), "gradle.properties").getAbsolutePath()));
        return target;
    }

    /** Whether the module's Kotlin is compiled for more than the one JVM whose sets are Java's: a multiplatform module, or an Android one. */
    static boolean hasPlatforms(Project project) {
        return isMultiplatform(project) || isAndroid(project);
    }

    static boolean isMultiplatform(Project project) {
        return project.getPluginManager().hasPlugin("org.jetbrains.kotlin.multiplatform");
    }

    private static boolean isAndroid(Project project) {
        return project.getPluginManager().hasPlugin("com.android.base");
    }

    /**
     * The module id: the project's path without its leading colon, "." for the root, and an included build's name before
     * it. Each build may have a buildSrc: an included build's has that build's name before it too.
     */
    static String id(Project project) {
        Gradle build = project.getGradle(), parent = build.getParent();
        String prefix = parent != null ? project.getRootProject().getName() : "";
        if (prefix.equals("buildSrc") && parent.getParent() != null) {
            prefix = parent.getRootProject().getName() + ":" + prefix;
        }
        return id(prefix, project.getPath());
    }

    /**
     * The build a project is in, by its path in the tree of builds: ":" for the one imported, ":tools", ":lib:buildSrc". No two
     * have one, as they may have a name. Where this Gradle does not tell it, its folder: then nothing of another build names it.
     */
    static String buildPath(Project project) {
        // Public since Gradle 8.3; before, the build's own, which is not.
        String path = within(call(project, "getBuildTreePath"), project.getPath());
        Object own = path == null ? call(project.getGradle(), "getIdentityPath") : null;
        return path != null ? path : own != null ? own.toString() : project.getRootDir().getAbsolutePath();
    }

    /** The build of a project that an artifact is of, as {@link #buildPath(Project)} has it; null where this Gradle does not tell. */
    static String buildPath(ProjectComponentIdentifier component) {
        String path = within(call(component, "getBuildTreePath"), component.getProjectPath());
        return path != null ? path : within(call(component, "getIdentityPath"), component.getProjectPath());
    }

    /** A project's path in the tree of builds without its path in its own build, which it ends with. */
    private static String within(Object treePath, String projectPath) {
        String path = treePath == null ? null : treePath.toString();
        if (path == null || ":".equals(projectPath)) {
            return path;
        }
        return !path.endsWith(projectPath) ? null : path.length() == projectPath.length() ? ":" : path.substring(0, path.length() - projectPath.length());
    }

    /** What a method answers that not every Gradle has; null of one that lacks it. */
    static Object call(Object target, String getter) {
        try {
            return target.getClass().getMethod(getter).invoke(target);
        } catch (ReflectiveOperationException | RuntimeException | LinkageError absent) {
            return null;
        }
    }

    private static String id(String buildPrefix, String path) {
        String own = ":".equals(path) ? "" : path.substring(1);
        if (buildPrefix.isEmpty()) {
            return own.isEmpty() ? "." : own;
        }
        return own.isEmpty() ? buildPrefix : buildPrefix + ":" + own;
    }

    private static void toolchain(Project project, JavaPluginExtension java, Map<String, Object> compile, Map<String, Object> run, List<String> problems) {
        if (java == null) {
            return;
        }
        Integer version = null;
        String compileHome = null;
        String runHome = null;
        JavaToolchainSpec spec = java.getToolchain();
        if (spec.getLanguageVersion().isPresent()) {
            version = spec.getLanguageVersion().get().asInt();
            JavaToolchainService service = project.getExtensions().getByType(JavaToolchainService.class);
            try {
                compileHome = service.compilerFor(spec).get().getMetadata().getInstallationPath().getAsFile().getAbsolutePath();
                runHome = service.launcherFor(spec).get().getMetadata().getInstallationPath().getAsFile().getAbsolutePath();
            } catch (RuntimeException missing) {
                problems.add("no JDK " + version + " for " + project.getPath() + ": " + firstLine(missing));
            }
        } else {
            Task compileJava = task(project, "compileJava", problems);
            try {
                if (compileJava instanceof JavaCompile && ((JavaCompile) compileJava).getOptions().getRelease().isPresent()) {
                    version = ((JavaCompile) compileJava).getOptions().getRelease().get();
                } else {
                    JavaVersion target = java.getTargetCompatibility();
                    version = target == null ? null : Integer.valueOf(target.getMajorVersion());
                }
            } catch (RuntimeException unread) {
                // A setting whose value only fails as it is asked for: the version is not known.
                problems.add(failed(project, "compileJava", UNREADABLE, unread));
            }
        }
        Map<String, Object> required = null;
        if (spec.getLanguageVersion().isPresent()) {
            // What the toolchain asks for, met or not: the host looks for an unmet one in the IDE's table.
            required = new LinkedHashMap<>();
            required.put("name", null);
            required.put("feature", version);
            required.put("vendor", null);
            required.put("source", "gradle-toolchain");
        }
        compile.put("javaHome", compileHome);
        compile.put("javaVersion", version);
        compile.put("vendor", null);
        compile.put("required", required);
        run.put("javaHome", runHome != null ? runHome : compileHome);
        run.put("javaVersion", version);
        run.put("vendor", null);
        run.put("required", required);
    }

    /** The task of a name; null where there is none, and where its own configuration fails, which {@code problems} is then told. */
    private static Task task(Project project, String name, List<String> problems) {
        try {
            return project.getTasks().findByName(name);
        } catch (RuntimeException wrong) {
            problems.add(failed(project, name, UNCONFIGURED, wrong));
            return null;
        }
    }

    private static final String UNCONFIGURED = "its configuration failed";
    private static final String UNREADABLE = "a setting of it could not be read";
    private static final String UNLISTED = "its sources could not be listed";

    /**
     * What went wrong with a task, as a person may be shown it and a cache keep it: the task, what failed of it and the type of the
     * exception. Its message is left out, as a build may put anything in it, a secret among the rest.
     */
    private static String failed(Project project, String task, String what, Throwable failure) {
        return "task " + taskPath(project, task) + ": " + what + " (" + failure.getClass().getSimpleName() + ")";
    }

    /**
     * The JavaCompile tasks by name, each with what is wrong with its own configuration, null for nothing. They are made before
     * anything else asks for one: Gradle fails the first who does, which may be a classpath, and then hands the task out half
     * configured. Only tasks of the type are: one registered and not made yet is known by it.
     */
    private static Map<String, String> javaCompiles(Project project, List<String> problems) {
        Map<String, String> compiles = new TreeMap<>();
        for (String name : new ArrayList<>(project.getTasks().withType(JavaCompile.class).getNames())) {
            String wrong = null;
            try {
                project.getTasks().getByName(name);
            } catch (RuntimeException failure) {
                wrong = failed(project, name, UNCONFIGURED, failure);
                problems.add(wrong);
            }
            compiles.put(name, wrong);
        }
        return compiles;
    }

    private static Set<File> testClasses(Project project, List<String> problems) {
        Set<File> dirs = new HashSet<>();
        for (String name : new ArrayList<>(project.getTasks().withType(Test.class).getNames())) {
            Task test = task(project, name, problems);
            try {
                if (test instanceof Test) {
                    dirs.addAll(((Test) test).getTestClassesDirs().getFiles());
                }
            } catch (RuntimeException unreadable) {
                // A test task whose classes are not a source set's.
            }
        }
        return dirs;
    }

    private static Map<String, Object> sourceSet(Project project, SourceSet set, SourceSetContainer sets, Set<File> testClasses, boolean kotlin, List<String> problems) {
        Map<String, Object> result = new LinkedHashMap<>();
        String id = id(project) + ":" + set.getName();
        result.put("id", id);
        result.put("key", set.getName());
        result.put("name", set.getName());
        List<File> classes = outputs(set, false);
        // With no folder to tell it by, as its compile task is wrong, it is what Gradle's java plugin calls it.
        boolean test = classes.isEmpty() ? set.getName().equals(SourceSet.TEST_SOURCE_SET_NAME) : classes.stream().anyMatch(testClasses::contains);
        result.put("test", test);
        File buildDir = project.getLayout().getBuildDirectory().get().getAsFile();
        List<Object> sources = new ArrayList<>();
        Set<File> seen = new HashSet<>();
        for (File dir : set.getJava().getSrcDirs()) {
            addRoot(sources, seen, dir, "java", buildDir);
        }
        Object kotlinDirs = set.getExtensions().findByName("kotlin");
        if (kotlinDirs instanceof SourceDirectorySet) {
            for (File dir : ((SourceDirectorySet) kotlinDirs).getSrcDirs()) {
                addRoot(sources, seen, dir, "kotlin", buildDir);
            }
        } else if (kotlin) {
            addRoot(sources, seen, project.file("src/" + set.getName() + "/kotlin"), "kotlin", buildDir);
        }
        for (File dir : set.getResources().getSrcDirs()) {
            addRoot(sources, seen, dir, "resources", buildDir);
        }
        result.put("sources", sources);
        result.put("outputs", paths(outputs(set, true)));
        Map<String, Object> modules = new LinkedHashMap<>();
        modules.put("compile", classpath(project, set.getCompileClasspath(), set.getCompileClasspathConfigurationName(), false, set, problems));
        modules.put("runtime", classpath(project, set.getRuntimeClasspath(), set.getRuntimeClasspathConfigurationName(), true, set, problems));
        result.put("dependencyModules", modules);
        // Its compilation's, which target() names here where there is one; without, nothing says how.
        result.put("compiler", null);
        result.put("jdk", null);
        result.put("compile", null);
        result.put("languages", languages(project, set, problems));
        result.put("generators", generators(project, set, buildDir));
        return result;
    }

    /** The set's Java folders that tasks write, with the tasks: those the build has run before it compiles the set. */
    private static List<Object> generators(Project project, SourceSet set, File buildDir) {
        List<Object> generators = new ArrayList<>();
        Map<Task, Set<File>> writes = null;
        for (File dir : set.getJava().getSrcDirs()) {
            Path root = dir.getAbsoluteFile().toPath();
            if (!root.startsWith(buildDir.getAbsoluteFile().toPath())) {
                continue;
            }
            if (writes == null) {
                writes = new LinkedHashMap<>();
                try {
                    for (Task task : set.getJava().getBuildDependencies().getDependencies(null)) {
                        writes.put(task, outputs(task));
                    }
                } catch (RuntimeException unready) {
                    // A dependency that only its task's run settles: the folder is known without what writes it.
                }
            }
            List<String> producers = new ArrayList<>();
            writes.forEach((task, outputs) -> {
                if (outputs.stream().map(File::toPath).anyMatch(output -> output.startsWith(root) || root.startsWith(output))) {
                    producers.add(taskPath(task.getProject(), task.getName()));
                }
            });
            if (producers.isEmpty()) {
                writes.keySet().forEach(task -> producers.add(taskPath(task.getProject(), task.getName())));
            }
            if (!producers.isEmpty()) {
                Collections.sort(producers);
                Map<String, Object> generator = new LinkedHashMap<>();
                generator.put("path", root.toString());
                generator.put("producers", producers);
                generators.add(generator);
            }
        }
        return generators;
    }

    private static Set<File> outputs(Task task) {
        try {
            return task.getOutputs().getFiles().getFiles();
        } catch (RuntimeException unready) {
            return Collections.emptySet();
        }
    }

    /** The set's sources in languages whose plugins add their folders and a compile task of their own to each set. */
    private static List<Object> languages(Project project, SourceSet set, List<String> problems) {
        List<Object> languages = new ArrayList<>();
        for (String language : Arrays.asList("groovy", "scala", "aspectj")) {
            Object sources = set.getExtensions().findByName(language);
            Task task = sources instanceof SourceDirectorySet ? task(project, set.getCompileTaskName(language), problems) : null;
            if (task == null) {
                continue;
            }
            List<File> folders = new ArrayList<>();
            Set<File> named = new LinkedHashSet<>(((SourceDirectorySet) sources).getSrcDirs());
            if (language.equals("aspectj")) {
                // Its plugin compiles the set's Java with the aspects, which may lie there too (Spring's all do).
                named.addAll(set.getJava().getSrcDirs());
            }
            for (File folder : named) {
                if (folder.isDirectory()) {
                    folders.add(folder.getAbsoluteFile());
                }
            }
            if (!folders.isEmpty()) {
                Map<String, Object> one = new LinkedHashMap<>();
                one.put("language", language);
                one.put("folders", paths(folders));
                one.put("task", taskPath(project, task.getName()));
                languages.add(one);
            }
        }
        return languages;
    }

    /** A task's path from the root of the build tree, where an included build's project has that build's name before it. */
    static String taskPath(Project project, String task) {
        String module = id(project);
        return ":" + (".".equals(module) ? "" : module + ":") + task;
    }

    /**
     * What a JavaCompile task compiles and how, but for one with something {@code wrong}. A set's own takes that set's sources, as Gradle's java plugin wires it; what any
     * other takes is told by the files themselves, as only the task knows where they are from.
     */
    static Map<String, Object> javaCompilation(Project project, String name, String wrong, SourceSet own, SourceSetContainer sets, boolean test, List<String> problems) {
        Map<String, Object> result = compilation(name, "java", test, selector(project, name));
        if (own != null) {
            result.put("sourceSets", Collections.singletonList(own.getName()));
        }
        if (wrong != null) {
            result.put("unknown", wrong);
            result.put("unplaced", own == null ? wrong : null);
            return result;
        }
        JavaCompile compile = (JavaCompile) project.getTasks().getByName(name);
        try {
            Directory classes = compile.getDestinationDirectory().getOrNull();
            if (classes != null) {
                result.put("outputs", Collections.singletonList(classes.getAsFile().getAbsolutePath()));
            }
        } catch (RuntimeException unready) {
            // Where it writes is for its run to say.
        }
        SourceSet filtered = own;
        if (own == null) {
            Placed placed = new Placed(project, sets);
            try {
                ((FileCollectionInternal) compile.getSource()).visitStructure(placed);
            } catch (RuntimeException | LinkageError unlisted) {
                placed.unknown = failed(project, name, UNLISTED, unlisted);
            }
            result.put("unplaced", placed.unplaced());
            // In the order the build has its sets, whichever of their files comes first.
            List<SourceSet> of = new ArrayList<>();
            for (SourceSet set : sets) {
                if (placed.unknown == null && placed.of.contains(set)) {
                    of.add(set);
                }
            }
            result.put("sourceSets", names(of));
            result.put("observed", true);
            filtered = placed.unknown == null && placed.of.size() == 1 && placed.filtered ? placed.of.get(0) : null;
        }
        try {
            Map<String, Object> compiler = compiler(compile, filtered, problems);
            result.put("compiler", compiler);
            if (writesNoClasses(compiler)) {
                result.put("outputs", Collections.emptyList());
            }
        } catch (RuntimeException unread) {
            result.put("unknown", failed(project, name, UNREADABLE, unread));
        }
        try {
            result.put("jdk", jdk(project, compile, own != null));
        } catch (RuntimeException unread) {
            // Not known: neither a home nor a requirement.
            Map<String, Object> jdk = new LinkedHashMap<>();
            jdk.put("javaHome", null);
            jdk.put("javaVersion", null);
            jdk.put("vendor", null);
            jdk.put("required", null);
            result.put("jdk", jdk);
            if (result.get("unknown") == null) {
                result.put("unknown", failed(project, name, UNREADABLE, unread));
            }
        }
        return result;
    }

    /** Whether the arguments, the last of them that says so, have javac run processors alone and write no classes. */
    private static boolean writesNoClasses(Map<String, Object> compiler) {
        String proc = (String) compiler.get("proc");
        for (Object argument : (List<?>) compiler.get("arguments")) {
            if (String.valueOf(argument).startsWith("-proc:")) {
                proc = String.valueOf(argument).substring("-proc:".length());
            }
        }
        return "only".equals(proc);
    }

    /**
     * What runs a task alone from the build that was opened, by its build's path in the tree of builds and its project's there:
     * {@code :core:compileJava}, {@code :tools:compileJava} for an included build's root project. Null where this Gradle does not
     * tell the build's path (the host then also takes out any that two tasks would share).
     */
    static String selector(Project project, String task) {
        String build = buildPath(project);
        if (!build.startsWith(":")) {
            return null;
        }
        String path = project.getPath();
        String within = ":".equals(path) ? "" : path;
        return (":".equals(build) ? "" : build) + within + ":" + task;
    }

    /**
     * Which sets a task's sources are in, by the files in their Java folders, read once and no further than {@link #MOST_LISTED}
     * files. Folders are listed, files named one by one are taken as they are, and an archive is not opened: its files are not
     * known. Gradle's own way of telling these apart (visitStructure) is not public, so a Gradle that has another makes the
     * membership unknown, as a cancelled import does.
     */
    private static final class Placed implements FileCollectionStructureVisitor {
        private final Project project;
        private final List<Map.Entry<Path, SourceSet>> roots = new ArrayList<>();
        final List<SourceSet> of = new ArrayList<>();
        /** Whether each file in a set's folder is one its patterns take, as where the task takes the set's own sources. */
        boolean filtered = true;
        String unknown;
        int files;
        int left;
        String firstLeft;
        boolean archive;

        Placed(Project project, SourceSetContainer sets) {
            this.project = project;
            for (SourceSet set : sets) {
                for (File root : set.getJava().getSrcDirs()) {
                    roots.add(new java.util.AbstractMap.SimpleImmutableEntry<>(root.getAbsoluteFile().toPath(), set));
                }
            }
        }

        @Override
        public void visitCollection(FileCollectionInternal.Source source, Iterable<File> contents) {
            for (File file : contents) {
                if (!take(file, null, null)) {
                    return;
                }
            }
        }

        @Override
        public void visitFileTree(File root, PatternSet patterns, FileTreeInternal tree) {
            Path from = root.getAbsoluteFile().toPath();
            tree.visit(new org.gradle.api.file.FileVisitor() {
                @Override
                public void visitDir(FileVisitDetails folder) {
                    if (unknown != null) {
                        folder.stopVisiting();
                    }
                }

                @Override
                public void visitFile(FileVisitDetails file) {
                    if (!take(file.getFile(), from, file)) {
                        file.stopVisiting();
                    }
                }
            });
        }

        @Override
        public void visitFileTreeBackedByFile(File file, FileTreeInternal tree, FileSystemMirroringFileTree source) {
            archive = true;
        }

        /** Places a file; false once the listing is to stop. */
        private boolean take(File file, Path from, FileVisitDetails element) {
            if (unknown != null) {
                return false;
            }
            if (++files > MOST_LISTED) {
                unknown = "it has more than " + MOST_LISTED + " sources, which are not listed";
                return false;
            }
            if (files % 256 == 0 && (Thread.currentThread().isInterrupted() || cancelled(project))) {
                unknown = "the import was cancelled as its sources were listed";
                return false;
            }
            Path path = file.getAbsoluteFile().toPath();
            boolean placed = false;
            for (Map.Entry<Path, SourceSet> root : roots) {
                if (path.startsWith(root.getKey())) {
                    placed = true;
                    if (!of.contains(root.getValue())) {
                        of.add(root.getValue());
                    }
                    // Its patterns are relative to the folder, as the element's path is where the task lists that folder.
                    filtered &= element != null && root.getKey().equals(from) && root.getValue().getJava().getFilter() instanceof PatternSet
                            && ((PatternSet) root.getValue().getJava().getFilter()).getAsSpec().isSatisfiedBy(element);
                }
            }
            if (!placed && left++ == 0) {
                firstLeft = path.toString();
            }
            return true;
        }

        /** What of the sources is in no set, and why; null where all are in one. */
        String unplaced() {
            if (unknown != null) {
                return "its sets are not known: " + unknown;
            }
            String archives = archive ? "some of its sources are in an archive, which is not opened" : null;
            if (files == 0) {
                return archives != null ? archives : "none of its sources is there";
            }
            String loose = left == 0 ? null : left + " of its " + files + " sources " + (left == 1 ? "is" : "are") + " in no source set, as " + firstLeft;
            return loose == null ? archives : archives == null ? loose : loose + "; " + archives;
        }
    }

    /** The most files of a task that is no set's own that are listed to tell which sets it compiles. */
    private static final int MOST_LISTED = 10_000;

    /** Whether the import is being cancelled, as Gradle's own token says; no where this Gradle does not tell. */
    private static boolean cancelled(Project project) {
        try {
            ClassLoader gradle = Project.class.getClassLoader();
            Class<?> type = Class.forName("org.gradle.initialization.BuildCancellationToken", false, gradle);
            Object services = Class.forName("org.gradle.api.internal.project.ProjectInternal", false, gradle).getMethod("getServices").invoke(project);
            Object token = Class.forName("org.gradle.internal.service.ServiceRegistry", false, gradle).getMethod("get", Class.class).invoke(services, type);
            return (Boolean) type.getMethod("isCancellationRequested").invoke(token);
        } catch (ReflectiveOperationException | LinkageError | RuntimeException other) {
            return false;
        }
    }

    /**
     * The Kotlin plugin's compile of a set, by its task; where the set has Kotlin and no task of the name the plugin gives one, that
     * there is one. Null where there is no Kotlin, by the plugin and its sources of the set, and nothing of Kotlin's is then touched.
     */
    private static Map<String, Object> kotlinCompilation(Project project, SourceSet set, boolean plugin, boolean test, List<String> problems, List<Runnable> later) {
        Object sources = set.getExtensions().findByName("kotlin");
        if (!(sources instanceof SourceDirectorySet) && !plugin) {
            return null;
        }
        String name = set.getCompileTaskName("kotlin");
        Map<String, Object> result;
        if (project.getTasks().getNames().contains(name)) {
            result = compilation(name, "kotlin", test, selector(project, name));
            Task task = null;
            try {
                task = project.getTasks().getByName(name);
                KotlinCompiles.read(project, task, set, taskPath(project, name), result, problems, later);
            } catch (RuntimeException | LinkageError wrong) {
                result.put("unknown", failed(project, name, UNCONFIGURED, wrong));
                problems.add(failed(project, name, UNCONFIGURED, wrong));
            }
            Object written = task == null ? null : call(task, "getDestinationDirectory");
            Object folder = written instanceof Provider ? call(written, "getOrNull") : null;
            if (folder instanceof Directory) {
                result.put("outputs", Collections.singletonList(((Directory) folder).getAsFile().getAbsolutePath()));
            }
        } else if (sources instanceof SourceDirectorySet && ((SourceDirectorySet) sources).getSrcDirs().stream().anyMatch(File::isDirectory)) {
            result = compilation("kotlin:" + set.getName(), "kotlin", test, null);
            result.put("unknown", "the task that compiles its Kotlin is not known");
        } else {
            return null;
        }
        result.put("sourceSets", Collections.singletonList(set.getName()));
        return result;
    }

    /** A compilation of which nothing more is known. */
    static Map<String, Object> compilation(String name, String language, boolean test, String selector) {
        Map<String, Object> result = new LinkedHashMap<>();
        result.put("name", name);
        result.put("language", language);
        result.put("target", "jvm");
        result.put("test", test);
        result.put("sourceSets", Collections.emptyList());
        result.put("unplaced", null);
        result.put("selector", selector);
        result.put("outputs", Collections.emptyList());
        result.put("compiler", null);
        result.put("kotlin", null);
        result.put("unknown", null);
        result.put("jdk", null);
        result.put("observed", false);
        return result;
    }

    private static List<String> names(List<SourceSet> sets) {
        List<String> names = new ArrayList<>();
        for (SourceSet set : sets) {
            names.add(set.getName());
        }
        return names;
    }

    /**
     * The JDK a compile runs on, which its task may be given apart from the project's toolchain; null where it
     * cannot be told without more than that. One this machine lacks is never downloaded to answer: it is what the compile
     * requires, and the host looks for it in the IDE's table. Of a task that is no set's {@code own}, whose toolchain nothing has
     * looked for yet, it is said not to be known where looking for it could download one.
     */
    private static Map<String, Object> jdk(Project project, JavaCompile compile, boolean own) {
        Map<String, Object> jdk = new LinkedHashMap<>();
        jdk.put("javaHome", null);
        jdk.put("javaVersion", null);
        jdk.put("vendor", null);
        jdk.put("required", null);
        CompileOptions options = compile.getOptions();
        if (options.isFork() && options.getForkOptions().getJavaHome() != null) {
            jdk.put("javaHome", options.getForkOptions().getJavaHome().getAbsolutePath());
            return jdk;
        }
        if (!own && downloads(project) && isTold(project, "org.gradle.jvm.toolchain.internal.install.JavaToolchainProvisioningService", "hasConfiguredToolchainRepositories")) {
            return jdk;
        }
        if (own && !atHand(project, options)) {
            return null;
        }
        try {
            JavaCompiler compiler = compile.getJavaCompiler().getOrNull();
            if (compiler == null) {
                return own ? null : jdk;
            }
            jdk.put("javaHome", compiler.getMetadata().getInstallationPath().getAsFile().getAbsolutePath());
            jdk.put("javaVersion", compiler.getMetadata().getLanguageVersion().asInt());
            jdk.put("vendor", compiler.getMetadata().getVendor());
            return jdk;
        } catch (RuntimeException missing) {
            Map<String, Object> required = required(missing);
            if (required == null) {
                return own ? null : jdk;
            }
            jdk.put("javaVersion", required.get("feature"));
            jdk.put("required", required);
            return jdk;
        }
    }

    private static final Pattern ASKED = Pattern.compile("languageVersion=(\\d+)(?:, vendor=([^,}]+))?");

    /** The toolchain a failed search says it was for: "matching: {languageVersion=22, vendor=any vendor, …}". */
    private static Map<String, Object> required(Throwable failure) {
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            Matcher asked = ASKED.matcher(String.valueOf(cause.getMessage()));
            if (asked.find()) {
                Map<String, Object> required = new LinkedHashMap<>();
                required.put("name", null);
                required.put("feature", Integer.valueOf(asked.group(1)));
                String vendor = asked.group(2);
                required.put("vendor", vendor == null || vendor.contains("any") ? null : vendor.trim());
                required.put("source", "gradle-toolchain");
                return required;
            }
        }
        return null;
    }

    /**
     * Whether the task's compiler can be asked for with nothing downloaded for it. Resolving the set's classpath has looked
     * for it already, except where a release says what that is for; there the JDK of that release must be among those Gradle
     * was told of (the IDE's table), or the project's own be new enough to be the one.
     */
    private static boolean atHand(Project project, CompileOptions options) {
        Integer release = options.getRelease().getOrNull();
        if (release == null || !downloads(project)) {
            return true;
        }
        JavaPluginExtension java = project.getExtensions().findByType(JavaPluginExtension.class);
        int own = java != null && java.getToolchain().getLanguageVersion().isPresent() ? java.getToolchain().getLanguageVersion().get().asInt()
                : Integer.parseInt(JavaVersion.current().getMajorVersion());
        if (release <= own) {
            return true;
        }
        String told = project.getProviders().gradleProperty("org.gradle.java.installations.paths").getOrElse("");
        for (String home : told.split(",")) {
            if (release.equals(feature(new File(home.trim(), "release")))) {
                return true;
            }
        }
        return false;
    }

    private static Integer feature(File file) {
        if (!file.isFile()) {
            return null;
        }
        try {
            Matcher version = VERSION.matcher(new String(Files.readAllBytes(file.toPath()), StandardCharsets.UTF_8));
            return version.find() ? Integer.valueOf(version.group(1)) : null;
        } catch (IOException unreadable) {
            return null;
        }
    }

    private static final Pattern VERSION = Pattern.compile("JAVA_VERSION=\"(?:1\\.)?(\\d+)");

    /** Whether Gradle downloads a toolchain it does not find, which only its internals say; yes where they do not. */
    private static boolean downloads(Project project) {
        return isTold(project, "org.gradle.jvm.toolchain.internal.ToolchainConfiguration", "isDownloadEnabled");
    }

    /** What a service of Gradle's own answers; yes where this Gradle has no such one. */
    private static boolean isTold(Project project, String service, String question) {
        try {
            ClassLoader gradle = Project.class.getClassLoader();
            Class<?> type = Class.forName(service, false, gradle);
            // Through the interfaces: what implements them is not public.
            Object services = Class.forName("org.gradle.api.internal.project.ProjectInternal", false, gradle).getMethod("getServices").invoke(project);
            Object asked = Class.forName("org.gradle.internal.service.ServiceRegistry", false, gradle).getMethod("get", Class.class)
                    .invoke(services, type);
            return (Boolean) type.getMethod(question).invoke(asked);
        } catch (ReflectiveOperationException | LinkageError | RuntimeException other) {
            return true;
        }
    }

    /**
     * How a JavaCompile task compiles, all of it as Gradle evaluates it: who set what, it does not tell. {@code set} is the one
     * whose patterns its sources come through; null for none.
     */
    private static Map<String, Object> compiler(JavaCompile compile, SourceSet set, List<String> problems) {
        CompileOptions options = compile.getOptions();
        Map<String, Object> result = new LinkedHashMap<>();
        Map<String, Object> origins = new LinkedHashMap<>();
        Integer release = options.getRelease().getOrNull();
        result.put("source", release != null ? null : level(compile::getSourceCompatibility));
        result.put("target", release != null ? null : level(compile::getTargetCompatibility));
        result.put("release", release == null ? null : String.valueOf(release));
        // Neither is a setting of Gradle's: its arguments say them.
        result.put("preview", null);
        result.put("parameters", null);
        result.put("encoding", options.getEncoding());
        Set<String> includes = new LinkedHashSet<>(set == null ? Collections.<String>emptySet() : set.getJava().getIncludes());
        if (includes.isEmpty()) {
            includes.addAll(compile.getIncludes());
        } else if (!compile.getIncludes().isEmpty()) {
            // The task takes from what the source set has taken, which no one list of patterns says: the files themselves do.
            includes = files(compile, set);
        }
        Set<String> excludes = new LinkedHashSet<>(set == null ? Collections.<String>emptySet() : set.getJava().getExcludes());
        excludes.addAll(compile.getExcludes());
        result.put("includes", new ArrayList<>(includes));
        result.put("excludes", new ArrayList<>(excludes));
        List<String> arguments = new ArrayList<>();
        try {
            for (Object argument : options.getAllCompilerArgs()) {
                arguments.add(String.valueOf(argument));
            }
        } catch (RuntimeException unready) {
            // An argument provider that answers only as its task runs: the build's own arguments stand, and there are more.
            origins.put("arguments", "unknown");
            arguments.clear();
            for (Object argument : options.getCompilerArgs()) {
                arguments.add(String.valueOf(argument));
            }
        }
        result.put("arguments", arguments);
        // Gradle never takes processors from the compile classpath, so an empty path means none, and so does no path.
        List<File> path = new ArrayList<>();
        FileCollection processors = options.getAnnotationProcessorPath();
        if (processors != null) {
            try {
                path.addAll(processors.getFiles());
            } catch (RuntimeException unresolved) {
                origins.put("processorPath", "unknown");
                problems.add(firstLine(unresolved));
            }
        }
        if (processors == null) {
            // As Gradle gives javac -proc:none for it, and never the compile classpath: no processors, told apart by its origin.
            origins.put("processorPath", "inferred");
        }
        result.put("proc", null);
        result.put("processorPath", paths(path));
        result.put("processors", Collections.emptyList());
        Directory generated = options.getGeneratedSourceOutputDirectory().getOrNull();
        result.put("generated", generated == null ? null : generated.getAsFile().getAbsolutePath());
        result.put("origin", "effective");
        result.put("origins", origins.isEmpty() ? null : origins);
        return result;
    }

    private static Set<String> files(JavaCompile compile, SourceSet set) {
        Set<String> files = new LinkedHashSet<>();
        for (File file : compile.getSource().getFiles()) {
            for (File root : set.getJava().getSrcDirs()) {
                if (file.toPath().startsWith(root.toPath())) {
                    files.add(root.toPath().relativize(file.toPath()).toString().replace(File.separatorChar, '/'));
                }
            }
        }
        return files;
    }

    private static String level(Supplier<String> task) {
        try {
            return task.get();
        } catch (RuntimeException unset) {
            return null;
        }
    }

    static void addRoot(List<Object> sources, Set<File> seen, File dir, String kind, File buildDir) {
        File absolute = dir.getAbsoluteFile();
        if (!seen.add(absolute)) {
            return;
        }
        Map<String, Object> root = new LinkedHashMap<>();
        root.put("uri", absolute.getPath());
        root.put("kind", kind);
        root.put("generated", absolute.toPath().startsWith(buildDir.getAbsoluteFile().toPath()));
        sources.add(root);
    }

    /** A source set's classes folders, and its resources folder for a runtime classpath. The folders are its compile tasks' to say:
     * where one is wrong there are none. */
    private static List<File> outputs(SourceSet set, boolean runtime) {
        List<File> outputs = new ArrayList<>();
        try {
            outputs.addAll(set.getOutput().getClassesDirs().getFiles());
        } catch (RuntimeException wrong) {
            // The task's own failure is the project's problem already.
        }
        if (runtime && set.getOutput().getResourcesDir() != null) {
            outputs.add(set.getOutput().getResourcesDir());
        }
        return outputs;
    }

    private static List<Object> classpath(Project project, FileCollection files, String configurationName, boolean runtime, SourceSet owner, List<String> problems) {
        Map<File, ResolvedArtifactResult> artifacts = new LinkedHashMap<>();
        Configuration configuration = project.getConfigurations().findByName(configurationName);
        if (configuration != null) {
            try {
                ArtifactCollection collection = configuration.getIncoming().artifactView(view -> view.setLenient(true)).getArtifacts();
                for (ResolvedArtifactResult artifact : collection.getArtifacts()) {
                    artifacts.put(artifact.getFile().getAbsoluteFile(), artifact);
                }
                for (Throwable failure : collection.getFailures()) {
                    problems.add(firstLine(failure));
                }
            } catch (RuntimeException failure) {
                problems.add(firstLine(failure));
            }
        }
        List<File> ordered = new ArrayList<>();
        try {
            for (File file : files.getFiles()) {
                ordered.add(file.getAbsoluteFile());
            }
        } catch (RuntimeException unresolved) {
            // What resolved, after the set's own outputs, in the order resolution gave.
            if (runtime) {
                ordered.addAll(outputs(owner, true));
            }
            ordered.addAll(artifacts.keySet());
        }
        List<Object> entries = new ArrayList<>();
        // A source set appears once, where it first comes: a project depending on itself (test fixtures) names its main again.
        Set<List<String>> seenSets = new HashSet<>();
        String build = buildPath(project);
        for (File file : ordered) {
            ResolvedArtifactResult artifact = artifacts.get(file);
            String coordinates = null;
            Used used = null;
            if (artifact != null) {
                ComponentIdentifier component = artifact.getId().getComponentIdentifier();
                if (component instanceof ProjectComponentIdentifier) {
                    used = used(project, build, (ProjectComponentIdentifier) component, artifact, file, runtime);
                    Project other = build.equals(used.build) ? project.findProject(used.project) : null;
                    if (other != null && hasPlatforms(other)) {
                        used.made = KotlinPlatforms.madeBy(other, configuration, artifact);
                    }
                } else if (component instanceof ModuleComponentIdentifier) {
                    coordinates = coordinates((ModuleComponentIdentifier) component, file);
                }
            } else {
                for (SourceSet set : project.getExtensions().getByType(SourceSetContainer.class)) {
                    if (outputs(set, true).contains(file)) {
                        used = new Used(build, project.getPath(), set.getName(), id(project), outputs(set, runtime), null);
                        break;
                    }
                }
            }
            if (used != null) {
                if (!seenSets.add(Arrays.asList(used.build, used.project, used.set))) {
                    continue;
                }
                for (File output : used.files) {
                    entries.add(entry(output.getPath(), null, used.id + ":" + used.set, used.target()));
                }
            } else {
                entries.add(entry(file.getPath(), coordinates, null, null));
            }
        }
        return entries;
    }

    /** A source set an entry of a classpath is the outputs of: which it is, the id its module is shown by, and its files. */
    static final class Used {
        final String build;
        final String project;
        final String set;
        final String id;
        final List<File> files;
        /** Why it is not known to be that one; null where it is. */
        final String unresolved;
        /** The compilation of the other's platforms that made it, or why it is not known; null for any other module's. */
        KotlinPlatforms.Made made;

        Used(String build, String project, String set, String id, List<File> files, String unresolved) {
            this.build = build;
            this.project = project;
            this.set = set;
            this.id = id;
            this.files = files;
            this.unresolved = unresolved;
        }

        Map<String, Object> target() {
            Map<String, Object> target = new LinkedHashMap<>();
            target.put("build", unresolved == null ? build : null);
            target.put("module", unresolved == null ? project : null);
            target.put("sourceSet", unresolved == null ? set : null);
            target.put("unresolved", unresolved);
            if (made != null) {
                target.put("compilation", made.compilation);
                target.put("compilationUnknown", made.why);
            }
            return target;
        }
    }

    /** The source set another project's artifact is the outputs of, and those outputs: by the files where that project is
     * this build's, else by the artifact's capability (the default one is main, {@code name-test-fixtures} is testFixtures). */
    static Used used(Project project, String build, ProjectComponentIdentifier component, ResolvedArtifactResult artifact, File file, boolean runtime) {
        String path = component.getProjectPath();
        String theirs = buildPath(component);
        // Each build has its own project of a path, ":" for one.
        Project other = build.equals(theirs) ? project.findProject(path) : null;
        SourceSetContainer sets = other != null ? other.getExtensions().findByType(SourceSetContainer.class) : null;
        if (sets != null) {
            for (SourceSet set : sets) {
                if (outputs(set, true).contains(file)) {
                    return new Used(build, path, set.getName(), id(other), outputs(set, runtime), null);
                }
            }
        }
        String capable = setByCapability(component, artifact);
        String name = capable == null ? "main" : capable;
        SourceSet matched = sets != null ? sets.findByName(name) : null;
        if (matched != null && isPlainJar(other, matched, file)) {
            return new Used(build, path, name, id(other), outputs(matched, runtime), null);
        }
        return new Used(theirs, path, name, other != null ? id(other) : id(buildName(component), path), Collections.singletonList(file),
                theirs == null ? "Gradle does not say which build " + component.getDisplayName() + " is in"
                        : capable == null ? "Gradle does not say which source set of " + component.getDisplayName() + " " + file.getName() + " is made of" : null);
    }

    /** Whether {@code file} is the source set's plain jar (only its own classes), not a shaded or custom archive. */
    private static boolean isPlainJar(Project project, SourceSet set, File file) {
        // What is wrong with a task of another project is that one's to say.
        List<String> theirs = new ArrayList<>();
        File plain = archiveFile(task(project, set.getJarTaskName(), theirs));
        if (plain == null || !file.getAbsoluteFile().equals(plain.getAbsoluteFile())) {
            return false;
        }
        File shadow = archiveFile(task(project, "shadowJar", theirs));
        return shadow == null || !file.getAbsoluteFile().equals(shadow.getAbsoluteFile());
    }

    private static File archiveFile(Task task) {
        if (task == null) {
            return null;
        }
        try {
            Object provider = task.getClass().getMethod("getArchiveFile").invoke(task);
            Object regularFile = provider.getClass().getMethod("get").invoke(provider);
            return (File) regularFile.getClass().getMethod("getAsFile").invoke(regularFile);
        } catch (ReflectiveOperationException | RuntimeException absent) {
            return null;
        }
    }

    /** Null where the capabilities the artifact has are neither the project's own nor named after one of its sets. */
    private static String setByCapability(ProjectComponentIdentifier component, ResolvedArtifactResult artifact) {
        String projectName = component.getProjectName();
        for (Capability capability : artifact.getVariant().getCapabilities()) {
            String name = capability.getName();
            if (name.equals(projectName)) {
                return "main";
            }
            if (name.startsWith(projectName + "-")) {
                String[] words = name.substring(projectName.length() + 1).split("-");
                StringBuilder camel = new StringBuilder(words[0]);
                for (int i = 1; i < words.length; i++) {
                    camel.append(Character.toUpperCase(words[i].charAt(0))).append(words[i].substring(1));
                }
                return camel.toString();
            }
        }
        return artifact.getVariant().getCapabilities().isEmpty() ? "main" : null;
    }

    /** The build an identifier names, "" for the root build (BuildIdentifier's build path since Gradle 8.2, else its name). */
    private static String buildName(ProjectComponentIdentifier component) {
        Object build = component.getBuild();
        for (String getter : new String[] {"getBuildPath", "getName"}) {
            try {
                Method method = build.getClass().getMethod(getter);
                String value = String.valueOf(method.invoke(build));
                if (getter.equals("getBuildPath")) {
                    return ":".equals(value) ? "" : value.substring(value.lastIndexOf(':') + 1);
                }
                return ":".equals(value) ? "" : value;
            } catch (ReflectiveOperationException | RuntimeException absent) {
                // Try the older name.
            }
        }
        return "";
    }

    static String coordinates(ModuleComponentIdentifier component, File file) {
        String base = component.getGroup() + ":" + component.getModule() + ":" + component.getVersion();
        String name = file.getName();
        String stem = component.getModule() + "-" + component.getVersion() + "-";
        int dot = name.lastIndexOf('.');
        if (name.startsWith(stem) && dot > stem.length()) {
            return base + ":" + name.substring(stem.length(), dot);
        }
        return base;
    }

    static Map<String, Object> entry(String path, String coordinates, String moduleRef, Map<String, Object> target) {
        Map<String, Object> entry = new LinkedHashMap<>();
        entry.put("path", path);
        entry.put("coordinates", coordinates);
        entry.put("moduleRef", moduleRef);
        entry.put("target", target);
        return entry;
    }

    private static List<String> tasks(Project project, List<String> problems) {
        Set<String> names = new TreeSet<>();
        Set<String> seen = new HashSet<>();
        // A task may register others as it is made.
        for (List<String> next = unseen(project, seen); !next.isEmpty(); next = unseen(project, seen)) {
            for (String name : next) {
                Task task = task(project, name, problems);
                String group = task == null ? null : task.getGroup();
                if ((group != null && TASK_GROUPS.contains(group.toLowerCase(Locale.ROOT))) || task != null && TASK_NAMES.contains(name)) {
                    names.add(name);
                }
            }
        }
        return new ArrayList<>(names);
    }

    private static List<String> unseen(Project project, Set<String> seen) {
        List<String> names = new ArrayList<>(project.getTasks().getNames());
        names.removeIf(name -> !seen.add(name));
        return names;
    }

    private static List<Object> mains(Project project) {
        Set<String> classes = new LinkedHashSet<>();
        JavaApplication application = project.getExtensions().findByType(JavaApplication.class);
        if (application != null && application.getMainClass().isPresent()) {
            classes.add(application.getMainClass().get());
        }
        Object boot = project.getExtensions().findByName("springBoot");
        if (boot != null) {
            try {
                Object property = boot.getClass().getMethod("getMainClass").invoke(boot);
                if (property instanceof Property && ((Property<?>) property).isPresent()) {
                    classes.add(String.valueOf(((Property<?>) property).get()));
                }
            } catch (ReflectiveOperationException | RuntimeException absent) {
                // A Boot plugin without a main class of its own; bootRun finds one when it runs.
            }
        }
        List<Object> mains = new ArrayList<>();
        for (String className : classes) {
            Map<String, Object> main = new LinkedHashMap<>();
            main.put("className", className);
            main.put("sourcePath", null);
            main.put("origin", "configured");
            mains.add(main);
        }
        return mains;
    }

    private static List<String> paths(List<File> files) {
        List<String> paths = new ArrayList<>();
        for (File file : files) {
            paths.add(file.getAbsolutePath());
        }
        return paths;
    }

    private static String firstLine(Throwable failure) {
        String said = null;
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            if (cause.getMessage() != null && !cause.getMessage().trim().isEmpty()) {
                said = cause.getMessage().trim();
                break;
            }
        }
        if (said == null) {
            return failure.getClass().getSimpleName();
        }
        int newline = said.indexOf('\n');
        return newline < 0 ? said : said.substring(0, newline).trim();
    }
}
