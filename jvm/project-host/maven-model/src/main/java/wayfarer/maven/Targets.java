package wayfarer.maven;

import java.io.File;
import java.io.IOException;
import java.nio.file.DirectoryStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collections;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;
import org.apache.maven.model.Plugin;
import org.apache.maven.model.PluginExecution;
import org.apache.maven.model.Profile;
import org.apache.maven.model.Resource;
import org.apache.maven.project.DependencyResolutionResult;
import org.apache.maven.project.MavenProject;
import org.codehaus.plexus.util.xml.Xpp3Dom;
import org.eclipse.aether.RepositorySystem;
import org.eclipse.aether.RepositorySystemSession;
import org.eclipse.aether.artifact.Artifact;
import org.eclipse.aether.graph.Dependency;
import org.eclipse.aether.graph.DependencyNode;

/**
 * One Maven module as a build target: the roots its effective model and its well-known source plugins name
 * (build-helper's add-source, the Kotlin plugin's source folders, existing generated-sources folders), its main and
 * test source sets with their classpaths ordered as Maven orders them, its compiler release, configured mains and
 * active profiles. Field names follow the host's protocol.
 */
final class Targets {
    private static final String BUILD_HELPER = "org.codehaus.mojo:build-helper-maven-plugin";
    private static final String KOTLIN = "org.jetbrains.kotlin:kotlin-maven-plugin";
    private static final String TOOLCHAINS = "org.apache.maven.plugins:maven-toolchains-plugin";
    private static final String BOOT = "org.springframework.boot:spring-boot-maven-plugin";
    private static final String EXEC = "org.codehaus.mojo:exec-maven-plugin";

    private final Path root;
    private final List<MavenProject> projects;
    private final MavenModel.Request request;
    private final Reactor reactor;
    private final List<File> failed = new ArrayList<>();
    private final Map<String, Compiles.Processors.Resolved> processorPaths = new LinkedHashMap<>();
    private final Map<String, KotlinCompiles.Descriptor> kotlinParameters = new LinkedHashMap<>();
    private final Map<String, Map<String, String>> generatorPhases = new LinkedHashMap<>();

    Targets(Path root, List<MavenProject> projects, Reactor reactor, MavenModel.Request request) {
        this.root = root;
        this.projects = projects;
        this.reactor = reactor;
        this.request = request;
    }

    private String path(MavenProject project) {
        return MavenModel.descriptor(root, project.getFile().toPath());
    }

    Target of(MavenProject project, DependencyResolutionResult resolved, String problem, RepositorySystem repositories, RepositorySystemSession session) {
        Target target = new Target();
        List<String> problems = new ArrayList<>();
        if (problem != null) {
            problems.add(problem);
        }
        Compiles compiles = new Compiles(project, request.userProperties);
        Compiles.Processors processors = new Compiles.Processors(repositories, session, processorPaths, problems::add);
        Compiles.Compiler compiler = compiles.of(false, processors);
        Path base = project.getBasedir().toPath();
        target.id = MavenModel.relative(root, base);
        target.path = path(project);
        target.displayName = project.getArtifactId();
        target.baseDirectory = base.toString();
        boolean kotlin = plugin(project, KOTLIN) != null;
        target.languageIds = kotlin ? List.of("java", "kotlin") : List.of("java");
        Integer release = compiles.namesLevel() ? release(compiler) : null;
        Requirement required = toolchain(project);
        // A release is a language level the import JDK compiles for; only a toolchains requirement asks for another JDK,
        // which the host then looks for in the IDE's table.
        Environment jvm = new Environment(required == null ? request.javaHome : null,
                release != null ? release : required != null ? required.feature() : feature(request.javaVersion), null, required);
        target.jvmBuildTarget = jvm;
        target.runEnvironment = jvm;
        target.activeProfiles = new ArrayList<>();
        for (Profile profile : project.getActiveProfiles()) {
            if ("pom".equals(profile.getSource()) || profile.getSource() == null || profile.getSource().contains(":")) {
                target.activeProfiles.add(profile.getId());
            }
        }
        target.tasks = new ArrayList<>(List.of("compile", "package", "test", "verify"));
        if (plugin(project, BOOT) != null) {
            target.tasks.add("spring-boot:run");
        }
        target.mainClasses = configuredMains(project);
        target.sourceSets = new ArrayList<>();
        target.siblings = siblings(project, resolved);
        Generators generators = new Generators(projects, session, generatorPhases);
        if (!"pom".equals(project.getPackaging())) {
            List<Dependency> dependencies = orderedDependencies(resolved);
            List<Compiles.Run> runs = compiles.runs();
            SourceSet main = main(project, kotlin, dependencies, compiles.roots(false));
            main.compiler = compiler;
            main.jdk = environment(compiles.jdk(false));
            main.languages = languages(project, false);
            main.generators = generators.of(project, false);
            main.own(compiles.own(runs, false));
            target.sourceSets.add(main);
            SourceSet test = test(project, kotlin, dependencies, compiles.roots(true));
            test.compiler = compiles.of(true, processors);
            test.jdk = environment(compiles.jdk(true));
            test.languages = languages(project, true);
            test.generators = generators.of(project, true);
            test.own(compiles.own(runs, true));
            target.sourceSets.add(test);
            for (Compiles.Extra extra : compiles.extras(processors.knownOnly())) {
                // An execution may be called main, and is not the module's main set.
                String key = "execution:" + extra.name();
                SourceSet set = new SourceSet(target.id + ":" + extra.name(), key, extra.name(), false,
                        dedupe(extra.roots().stream().map(path -> new SourceItem(path, "java", false)).toList()), List.of(extra.output()));
                // Compiled over the main classes, which it stands in for on a newer Java.
                List<DependencyModule> compile = new ArrayList<>(List.of(self(project, false)));
                compile.addAll(main.dependencyModules.get("compile"));
                set.dependencyModules.put("compile", compile);
                List<DependencyModule> runtime = new ArrayList<>(List.of(new DependencyModule(extra.output(), null, set.id, Reference.to(target.path, key))));
                runtime.addAll(main.dependencyModules.get("runtime"));
                set.dependencyModules.put("runtime", runtime);
                set.compiler = extra.settings();
                set.jdk = environment(extra.jdk());
                set.own(runs.stream().filter(run -> !run.test() && run.execution().getId().equals(extra.name())).findFirst().orElse(null));
                target.sourceSets.add(set);
            }
            for (Compiles.Run run : runs) {
                target.compilations.add(compilation(project, run, target.sourceSets, compiles, processors));
            }
            if (kotlin) {
                KotlinCompiles kotlins = new KotlinCompiles(project, plugin(project, KOTLIN), request.userProperties, processors, session, kotlinParameters);
                kotlinCompilations(project, main, compiles, kotlins, target.compilations);
                kotlinCompilations(project, test, compiles, kotlins, target.compilations);
            }
        }
        target.problem = problems.isEmpty() ? null : String.join("; ", new LinkedHashSet<>(problems));
        return target;
    }

    /** An execution over the sets whose folders it is given. What its own set, if it has one, would say of it is said here alone. */
    private static Compilation compilation(MavenProject project, Compiles.Run run, List<SourceSet> sets, Compiles compiles, Compiles.Processors processors) {
        SourceSet own = sets.stream().filter(set -> run.name().equals(set.compile)).findFirst().orElse(null);
        List<String> named = compiles.roots(run.execution());
        List<File> roots = (named != null ? named : run.test() ? project.getTestCompileSourceRoots() : project.getCompileSourceRoots()).stream().map(File::new).toList();
        Set<File> placed = new LinkedHashSet<>();
        List<String> of = new ArrayList<>();
        for (SourceSet set : sets) {
            List<File> has = set.sources.stream().filter(source -> "java".equals(source.kind())).map(source -> new File(source.uri())).filter(roots::contains).toList();
            if (set == own || !has.isEmpty()) {
                of.add(set.key);
                placed.addAll(has);
            }
        }
        List<String> left = roots.stream().filter(root -> !placed.contains(root)).map(File::getPath).toList();
        Compiles.Compiler settings = own != null ? own.compiler : compiles.settings(run.execution(), run.test(), processors.knownOnly());
        Environment jdk = own != null ? own.jdk : environment(Compiles.jdk(run.execution()));
        if (own != null) {
            own.compiler = null;
            own.jdk = null;
        }
        String unplaced = !left.isEmpty() ? String.join(", ", left) + (left.size() == 1 ? " is" : " are") + " in no source set"
                : of.isEmpty() ? "it is given no source folder" : null;
        return new Compilation(run.name(), "java", run.test(), of, unplaced,
                "compiler:" + run.name(), compiles.outputs(run, settings), settings,
                Compiles.isPathUnknown(settings) ? "its processor path is not resolved, as that would ask the repositories again" : null, jdk);
    }

    /** The Kotlin plugin's compiles of a set: its executions, or, where the plugin binds them as Maven runs, that there is one. */
    private static void kotlinCompilations(MavenProject project, SourceSet set, Compiles compiles, KotlinCompiles kotlins, List<Compilation> found) {
        // Of each execution that compiles the set's Java, for a newer Java too.
        List<Compilation> runs = found.stream().filter(one -> "java".equals(one.language()) && one.test() == set.test && one.sourceSets().contains(set.key)).toList();
        List<String> java = runs.isEmpty() ? null : runs.stream().flatMap(one -> one.outputs().stream()).distinct().toList();
        String goal = set.test ? "test-compile" : "compile";
        boolean named = false;
        for (PluginExecution execution : plugin(project, KOTLIN).getExecutions()) {
            if (!execution.getGoals().contains(goal)) {
                continue;
            }
            named = true;
            if (!"none".equals(execution.getPhase()) && !(set.test && compiles.skips(execution, true))) {
                String name = "kotlin:" + goal + "@" + execution.getId();
                KotlinCompiles.Read read = kotlins.of(execution, set.test, java);
                found.add(new Compilation(name, "kotlin", "jvm", set.test, List.of(set.key), null, name, set.outputs, null, read.kotlin(), read.unknown(),
                        environment(read.jdk()), false));
            }
        }
        if (!named && set.sources.stream().anyMatch(source -> "kotlin".equals(source.kind()) && Files.isDirectory(Path.of(source.uri())))) {
            found.add(new Compilation("kotlin:" + set.key, "kotlin", set.test, List.of(set.key), null, null, set.outputs, null,
                    "the execution that compiles its Kotlin is not known", null));
        }
    }

    /** The folders the Groovy, Scala and AspectJ plugins look in, where the module has them; AspectJ's also among the Java. */
    private static List<LanguageSources> languages(MavenProject project, boolean test) {
        List<LanguageSources> languages = new ArrayList<>();
        Path source = project.getBasedir().toPath().resolve("src").resolve(test ? "test" : "main");
        for (String language : List.of("groovy", "scala", "aspectj")) {
            List<String> names = !language.equals("aspectj") ? List.of(language)
                    : project.getBuildPlugins().stream().anyMatch(plugin -> "aspectj-maven-plugin".equals(plugin.getArtifactId()))
                            ? List.of("aspect", "aspectj", "java") : List.of("aspect", "aspectj");
            List<String> folders = names.stream().map(source::resolve).filter(java.nio.file.Files::isDirectory).map(Path::toString).toList();
            if (!folders.isEmpty()) {
                languages.add(new LanguageSources(language, folders, null));
            }
        }
        return languages;
    }

    /** A module whose model Maven could not build: where it is, and why. */
    Target failed(File pom, List<String> why) {
        failed.add(pom);
        Path base = pom.toPath().getParent();
        Target target = new Target();
        target.id = MavenModel.relative(root, base);
        target.path = MavenModel.descriptor(root, pom.toPath());
        target.displayName = base.getFileName().toString();
        target.baseDirectory = base.toString();
        target.languageIds = List.of("java");
        target.sourceSets = List.of();
        target.tasks = List.of();
        target.mainClasses = List.of();
        target.activeProfiles = List.of();
        target.problem = why.isEmpty() ? "Maven could not read " + pom : String.join("; ", why);
        return target;
    }

    /** What the module depends on of the build's other modules, as its model declares it, and what it unpacks of them. */
    private List<Sibling> siblings(MavenProject project, DependencyResolutionResult resolved) {
        Set<Sibling> siblings = new LinkedHashSet<>();
        boolean files = takesFiles(project);
        for (org.apache.maven.model.Dependency dependency : project.getDependencies()) {
            add(siblings, project, resolved, dependency.getGroupId(), dependency.getArtifactId(), dependency.getVersion(), dependency.getType(), dependency.getClassifier(),
                    files ? PACKAGED : dependency.getScope());
        }
        for (Plugin plugin : project.getBuildPlugins()) {
            for (PluginExecution execution : plugin.getExecutions()) {
                // maven-dependency-plugin's unpack and copy.
                Xpp3Dom items = execution.getConfiguration() instanceof Xpp3Dom configuration ? configuration.getChild("artifactItems") : null;
                for (Xpp3Dom item : items == null || "none".equals(execution.getPhase()) ? new Xpp3Dom[0] : items.getChildren()) {
                    add(siblings, project, resolved, text(item.getChild("groupId")), text(item.getChild("artifactId")), text(item.getChild("version")), text(item.getChild("type")),
                            text(item.getChild("classifier")), PACKAGED);
                }
            }
        }
        return new ArrayList<>(siblings);
    }

    /** The scope of a sibling whose packaged file is wanted, whatever it is of. */
    private static final String PACKAGED = "packaged";

    /** Whether maven-dependency-plugin unpacks or copies what the module depends on (guava-gwt), which takes files alone, its
     * test dependencies' among them. */
    private static boolean takesFiles(MavenProject project) {
        Plugin dependency = plugin(project, "org.apache.maven.plugins:maven-dependency-plugin");
        return dependency != null && dependency.getExecutions().stream().anyMatch(execution -> !"none".equals(execution.getPhase())
                && (execution.getGoals().contains("unpack-dependencies") || execution.getGoals().contains("copy-dependencies")));
    }

    /** Adds the module of the build that a dependency is, if it is one: of the version it asks for, as the classpath has it. */
    private void add(Set<Sibling> siblings, MavenProject project, DependencyResolutionResult resolved, String group, String artifact, String version,
            String type, String classifier, String scope) {
        List<MavenProject> found = reactor.find(group, artifact, version(project, resolved, group, artifact, version));
        if (found.isEmpty() || found.size() == 1 && found.get(0) == project) {
            return;
        }
        String coordinates = group + ":" + artifact + ":" + found.get(0).getVersion();
        siblings.add(new Sibling(found.size() == 1 ? MavenModel.relative(root, found.get(0).getBasedir().toPath()) : coordinates,
                type == null ? "jar" : type, classifier == null ? "" : classifier, scope == null ? "compile" : scope,
                found.size() == 1 ? Reference.to(path(found.get(0)), null) : Reference.unresolved(several(coordinates, found))));
    }

    /** The version a dependency comes to: the one it names, else (a range, or a plugin's item that names none) the one resolved
     * or managed for the module; null where none says. */
    private static String version(MavenProject project, DependencyResolutionResult resolved, String group, String artifact, String named) {
        if (named != null && !named.startsWith("[") && !named.startsWith("(")) {
            return named;
        }
        for (Dependency dependency : resolved == null ? List.<Dependency>of() : resolved.getDependencies()) {
            if (dependency.getArtifact().getGroupId().equals(group) && dependency.getArtifact().getArtifactId().equals(artifact)) {
                return dependency.getArtifact().getBaseVersion();
            }
        }
        for (org.apache.maven.model.Dependency managed : project.getDependencyManagement() == null ? List.<org.apache.maven.model.Dependency>of()
                : project.getDependencyManagement().getDependencies()) {
            if (managed.getGroupId().equals(group) && managed.getArtifactId().equals(artifact)) {
                return managed.getVersion();
            }
        }
        return named;
    }

    private String several(String coordinates, List<MavenProject> modules) {
        return modules.size() + " modules of the build are " + coordinates + ": " + String.join(", ", modules.stream().map(this::path).toList());
    }

    private SourceSet main(MavenProject project, boolean kotlin, List<Dependency> dependencies, List<String> named) {
        Set<String> java = new LinkedHashSet<>(named != null ? named : project.getCompileSourceRoots());
        java.addAll(helperRoots(project, "add-source"));
        List<SourceItem> sources = new ArrayList<>();
        java.forEach(path -> sources.add(new SourceItem(path, "java", false)));
        if (kotlin) {
            kotlinRoots(project, false).forEach(path -> sources.add(new SourceItem(path, "kotlin", false)));
        }
        generated(project, "generated-sources").forEach(path -> sources.add(new SourceItem(path, "java", true)));
        for (Resource resource : project.getResources()) {
            sources.add(new SourceItem(absolute(project, resource.getDirectory()), "resources", false));
        }
        helperRoots(project, "add-resource").forEach(path -> sources.add(new SourceItem(path, "resources", false)));
        String id = MavenModel.relative(root, project.getBasedir().toPath());
        SourceSet set = new SourceSet(id + ":main", "main", "main", false, dedupe(sources),
                List.of(project.getBuild().getOutputDirectory()));
        set.dependencyModules.put("compile", entries(dependencies, Set.of("compile", "provided", "system"), null));
        set.dependencyModules.put("runtime", entries(dependencies, Set.of("compile", "runtime"), self(project, false)));
        return set;
    }

    private SourceSet test(MavenProject project, boolean kotlin, List<Dependency> dependencies, List<String> named) {
        Set<String> java = new LinkedHashSet<>(named != null ? named : project.getTestCompileSourceRoots());
        java.addAll(helperRoots(project, "add-test-source"));
        List<SourceItem> sources = new ArrayList<>();
        java.forEach(path -> sources.add(new SourceItem(path, "java", false)));
        if (kotlin) {
            kotlinRoots(project, true).forEach(path -> sources.add(new SourceItem(path, "kotlin", false)));
        }
        generated(project, "generated-test-sources").forEach(path -> sources.add(new SourceItem(path, "java", true)));
        for (Resource resource : project.getTestResources()) {
            sources.add(new SourceItem(absolute(project, resource.getDirectory()), "resources", false));
        }
        helperRoots(project, "add-test-resource").forEach(path -> sources.add(new SourceItem(path, "resources", false)));
        String id = MavenModel.relative(root, project.getBasedir().toPath());
        SourceSet set = new SourceSet(id + ":test", "test", "test", true, dedupe(sources),
                List.of(project.getBuild().getTestOutputDirectory()));
        Set<String> all = Set.of("compile", "provided", "system", "runtime", "test");
        List<DependencyModule> compile = new ArrayList<>();
        compile.add(self(project, false));
        compile.addAll(entries(dependencies, all, null));
        set.dependencyModules.put("compile", compile);
        List<DependencyModule> runtime = new ArrayList<>();
        runtime.add(self(project, true));
        runtime.add(self(project, false));
        runtime.addAll(entries(dependencies, all, null));
        set.dependencyModules.put("runtime", runtime);
        return set;
    }

    private DependencyModule self(MavenProject project, boolean test) {
        String set = test ? "test" : "main";
        return module(project, test ? project.getBuild().getTestOutputDirectory() : project.getBuild().getOutputDirectory(), set, Reference.to(path(project), set));
    }

    private DependencyModule module(MavenProject project, String file, String set, Reference target) {
        return new DependencyModule(file, null, MavenModel.relative(root, project.getBasedir().toPath()) + ":" + set, target);
    }

    /** What an artifact of a module is of it: the set whose folder it is, or a file it packaged, shown by its main set and of no one. */
    private DependencyModule module(MavenProject project, Artifact artifact) {
        String set = Reactor.set(artifact);
        return module(project, artifact.getFile().getPath(), "tests".equals(artifact.getClassifier()) ? "test" : "main",
                set != null ? Reference.to(path(project), set) : Reference.unresolved(artifact.getFile().getName() + " is a file " + path(project) + " packages"));
    }

    private List<DependencyModule> entries(List<Dependency> dependencies, Set<String> scopes, DependencyModule first) {
        List<DependencyModule> entries = new ArrayList<>();
        if (first != null) {
            entries.add(first);
        }
        for (Dependency dependency : dependencies) {
            if (!scopes.contains(dependency.getScope())) {
                continue;
            }
            Artifact artifact = dependency.getArtifact();
            String coordinates = artifact.getGroupId() + ":" + artifact.getArtifactId() + ":" + artifact.getBaseVersion()
                    + (artifact.getClassifier().isEmpty() ? "" : ":" + artifact.getClassifier());
            List<MavenProject> siblings = reactor.find(artifact.getGroupId(), artifact.getArtifactId(), artifact.getBaseVersion());
            if (siblings.size() > 1) {
                // No file of either stands in for it, nor one the repository has of an earlier build.
                entries.add(new DependencyModule(null, coordinates, null, Reference.unresolved(several(coordinates, siblings))));
            } else if (artifact.getFile() != null) {
                entries.add(siblings.isEmpty() ? new DependencyModule(artifact.getFile().getPath(), coordinates, null, null) : module(siblings.get(0), artifact));
            }
        }
        return entries;
    }

    private static List<String> helperRoots(MavenProject project, String goal) {
        Plugin helper = plugin(project, BUILD_HELPER);
        List<String> roots = new ArrayList<>();
        if (helper == null) {
            return roots;
        }
        String element = goal.endsWith("resource") ? "resources" : "sources";
        for (PluginExecution execution : helper.getExecutions()) {
            if (!execution.getGoals().contains(goal) || !(execution.getConfiguration() instanceof Xpp3Dom configuration)) {
                continue;
            }
            Xpp3Dom list = configuration.getChild(element);
            if (list == null) {
                continue;
            }
            for (Xpp3Dom item : list.getChildren()) {
                String path = element.equals("resources") ? text(item.getChild("directory")) : item.getValue();
                if (path != null && !path.isBlank()) {
                    roots.add(absolute(project, path.strip()));
                }
            }
        }
        return roots;
    }

    private static List<String> kotlinRoots(MavenProject project, boolean test) {
        Plugin plugin = plugin(project, KOTLIN);
        List<String> roots = new ArrayList<>();
        for (PluginExecution execution : plugin.getExecutions()) {
            boolean testGoal = execution.getGoals().contains("test-compile");
            if (testGoal != test || !(execution.getConfiguration() instanceof Xpp3Dom configuration) || configuration.getChild("sourceDirs") == null) {
                continue;
            }
            for (Xpp3Dom dir : configuration.getChild("sourceDirs").getChildren()) {
                if (dir.getValue() != null && !dir.getValue().isBlank()) {
                    roots.add(absolute(project, dir.getValue().strip()));
                }
            }
        }
        if (roots.isEmpty()) {
            roots.add(absolute(project, test ? "src/test/kotlin" : "src/main/kotlin"));
        }
        return roots;
    }

    private static List<String> generated(MavenProject project, String folder) {
        Path generated = Path.of(project.getBuild().getDirectory(), folder);
        List<String> roots = new ArrayList<>();
        if (!Files.isDirectory(generated)) {
            return roots;
        }
        try (DirectoryStream<Path> children = Files.newDirectoryStream(generated, Files::isDirectory)) {
            Set<String> sorted = new TreeSet<>();
            children.forEach(child -> sorted.add(child.toString()));
            roots.addAll(sorted);
        } catch (IOException unreadable) {
            System.err.println("wayfarer maven: could not list " + generated + ": " + unreadable);
        }
        return roots;
    }

    /**
     * The mains the exec and Boot plugins name, and the {@code start-class} property. A value still holding an expression
     * names none: spring-boot-starter-parent configures the Boot plugin's {@code mainClass} as {@code ${start-class}},
     * which stays as written when the project sets no {@code start-class}, and the plugin then finds the class itself.
     */
    private static List<MainClass> configuredMains(MavenProject project) {
        Map<String, MainClass> mains = new LinkedHashMap<>();
        for (String key : List.of(EXEC, BOOT)) {
            Plugin plugin = plugin(project, key);
            if (plugin != null && plugin.getConfiguration() instanceof Xpp3Dom configuration) {
                addMain(mains, text(configuration.getChild("mainClass")));
            }
        }
        addMain(mains, project.getProperties().getProperty("start-class"));
        return new ArrayList<>(mains.values());
    }

    private static void addMain(Map<String, MainClass> mains, String className) {
        if (className != null && !className.isBlank() && !className.contains("${")) {
            mains.putIfAbsent(className.strip(), new MainClass(className.strip(), null, "configured", "main"));
        }
    }

    /** The Java the main sources are compiled for, as the build says it: its release, else its target, else its source. */
    private static Integer release(Compiles.Compiler compiler) {
        for (String value : new String[] {compiler.release, compiler.target, compiler.source}) {
            Integer feature = feature(value);
            if (feature != null) {
                return feature;
            }
        }
        return null;
    }

    /** The JDK maven-toolchains-plugin asks for (its jdk version and vendor), in its own or an execution's configuration. */
    private static Requirement toolchain(MavenProject project) {
        Plugin toolchains = plugin(project, TOOLCHAINS);
        if (toolchains == null) {
            return null;
        }
        List<Object> configurations = new ArrayList<>();
        configurations.add(toolchains.getConfiguration());
        toolchains.getExecutions().forEach(execution -> configurations.add(execution.getConfiguration()));
        for (Object configuration : configurations) {
            if (configuration instanceof Xpp3Dom dom && dom.getChild("toolchains") != null && dom.getChild("toolchains").getChild("jdk") != null) {
                Requirement required = requirement(dom.getChild("toolchains").getChild("jdk"));
                if (required != null) {
                    return required;
                }
            }
        }
        return null;
    }

    /** What a JDK toolchain's version and vendor ask for; null for none, and for one that names no release. */
    static Requirement requirement(Xpp3Dom jdk) {
        if (jdk == null) {
            return null;
        }
        String version = text(jdk.getChild("version"));
        Integer feature = feature(version == null ? null : version.strip().replaceFirst("^[\\[(]", ""));
        if (feature == null) {
            return null;
        }
        String vendor = text(jdk.getChild("vendor"));
        return new Requirement(null, feature, vendor == null || vendor.isBlank() || vendor.contains("${") ? null : vendor.strip(), "maven-release");
    }

    private static Environment environment(Requirement required) {
        return required == null ? null : new Environment(null, required.feature(), null, required);
    }

    static Integer feature(String version) {
        if (version == null || version.isBlank() || version.contains("${")) {
            return null;
        }
        String rest = version.strip().startsWith("1.") ? version.strip().substring(2) : version.strip();
        int end = 0;
        while (end < rest.length() && Character.isDigit(rest.charAt(end))) {
            end++;
        }
        return end == 0 ? null : Integer.parseInt(rest.substring(0, end));
    }

    List<String> buildInputs(File rootFolder, File userSettings, File globalSettings) {
        Set<String> inputs = new LinkedHashSet<>();
        for (MavenProject project : projects) {
            for (MavenProject p = project; p != null; p = p.getParent()) {
                if (p.getFile() != null) {
                    inputs.add(p.getFile().getPath());
                }
            }
        }
        failed.forEach(pom -> inputs.add(pom.getPath()));
        for (String name : List.of("maven.config", "jvm.config", "extensions.xml")) {
            inputs.add(new File(new File(rootFolder, ".mvn"), name).getPath());
        }
        inputs.add(new File(new File(new File(rootFolder, ".mvn"), "wrapper"), "maven-wrapper.properties").getPath());
        if (userSettings != null) {
            inputs.add(userSettings.getPath());
        }
        if (globalSettings != null) {
            inputs.add(globalSettings.getPath());
        }
        return new ArrayList<>(inputs);
    }

    private static Plugin plugin(MavenProject project, String key) {
        return project.getBuild() == null ? null : project.getBuild().getPluginsAsMap().get(key);
    }

    private static String text(Xpp3Dom element) {
        return element == null ? null : element.getValue();
    }

    static String absolute(MavenProject project, String path) {
        File file = new File(path);
        return (file.isAbsolute() ? file : new File(project.getBasedir(), path)).toPath().normalize().toString();
    }

    private static List<SourceItem> dedupe(List<SourceItem> sources) {
        Map<String, SourceItem> unique = new LinkedHashMap<>();
        for (SourceItem source : sources) {
            unique.putIfAbsent(source.uri, source);
        }
        return new ArrayList<>(unique.values());
    }

    // The protocol's build target, as JSON field names.
    static final class Target {
        String id;
        final String build = Reference.BUILD;
        String path;
        String displayName;
        String baseDirectory;
        List<String> languageIds;
        Environment jvmBuildTarget;
        Environment runEnvironment;
        List<SourceSet> sourceSets;
        List<String> tasks;
        List<MainClass> mainClasses;
        List<String> activeProfiles;
        List<String> absentLibraries = List.of();
        String problem;
        List<Sibling> siblings = List.of();
        final List<Compilation> compilations = new ArrayList<>();
    }

    /** {@code kotlin} is a {@link KotlinCompiles.Kotlin}, and written as one: by its type here, the writer of a module without any would load it. */
    record Compilation(String name, String language, String target, boolean test, List<String> sourceSets, String unplaced, String selector, List<String> outputs,
            Compiles.Compiler compiler, Object kotlin, String unknown, Environment jdk, boolean observed) {
        Compilation(String name, String language, boolean test, List<String> sourceSets, String unplaced, String selector, List<String> outputs,
                Compiles.Compiler compiler, String unknown, Environment jdk) {
            this(name, language, "jvm", test, sourceSets, unplaced, selector, outputs, compiler, null, unknown, jdk, false);
        }
    }

    record Environment(String javaHome, Integer javaVersion, String vendor, Requirement required) {
    }

    record Requirement(String name, Integer feature, String vendor, String source) {
    }

    static final class SourceSet {
        final String id;
        final String key;
        final String name;
        final boolean test;
        final List<SourceItem> sources;
        final List<String> outputs;
        final Map<String, List<DependencyModule>> dependencyModules = new LinkedHashMap<>();
        Compiles.Compiler compiler;
        Environment jdk;
        List<LanguageSources> languages = List.of();
        List<Generator> generators = List.of();
        String compile;

        /** The run that compiles the set; none where it is null, and {@code compiler} is then how it would be. */
        void own(Compiles.Run run) {
            compile = run == null ? null : run.name();
        }

        SourceSet(String id, String key, String name, boolean test, List<SourceItem> sources, List<String> outputs) {
            this.id = id;
            this.key = key;
            this.name = name;
            this.test = test;
            this.sources = sources;
            this.outputs = outputs;
        }
    }

    /**
     * Dependencies in Maven's pre-order classpath order: Maven 3.10's Resolver 2.0 returns
     * {@code getDependencies()} breadth-first, while Maven's own classpath walks the graph depth-first.
     */
    private static List<Dependency> orderedDependencies(DependencyResolutionResult resolved) {
        if (resolved == null) {
            return List.of();
        }
        List<Dependency> flat = resolved.getDependencies();
        DependencyNode graph = resolved.getDependencyGraph();
        if (graph == null || flat.isEmpty()) {
            return flat;
        }
        Set<Dependency> allowed = Collections.newSetFromMap(new IdentityHashMap<>());
        allowed.addAll(flat);
        List<Dependency> ordered = new ArrayList<>(flat.size());
        Set<DependencyNode> seen = Collections.newSetFromMap(new IdentityHashMap<>());
        walk(graph, allowed, ordered, seen);
        for (Dependency leftover : flat) {
            if (allowed.remove(leftover)) {
                ordered.add(leftover);
            }
        }
        return ordered;
    }

    private static void walk(DependencyNode node, Set<Dependency> allowed, List<Dependency> ordered, Set<DependencyNode> seen) {
        if (!seen.add(node)) {
            return;
        }
        Dependency dependency = node.getDependency();
        if (dependency != null && allowed.remove(dependency)) {
            ordered.add(dependency);
        }
        for (DependencyNode child : node.getChildren()) {
            walk(child, allowed, ordered, seen);
        }
    }

    record LanguageSources(String language, List<String> folders, String task) {
    }

    record Generator(String path, List<String> producers) {
    }

    record Sibling(String module, String type, String classifier, String scope, Reference target) {
    }

    record SourceItem(String uri, String kind, boolean generated) {
    }

    record DependencyModule(String path, String coordinates, String moduleRef, Reference target) {
    }

    record Reference(String build, String module, String sourceSet, String unresolved) {
        /** A reactor is one build. */
        static final String BUILD = ":";

        static Reference to(String module, String sourceSet) {
            return new Reference(BUILD, module, sourceSet, null);
        }

        static Reference unresolved(String why) {
            return new Reference(null, null, null, why);
        }
    }

    record MainClass(String className, String sourcePath, String origin, String sourceSet) {
    }
}
