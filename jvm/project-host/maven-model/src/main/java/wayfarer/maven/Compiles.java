package wayfarer.maven;

import java.io.File;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.function.Consumer;
import org.apache.maven.RepositoryUtils;
import org.apache.maven.model.Dependency;
import org.apache.maven.model.Plugin;
import org.apache.maven.model.PluginExecution;
import org.apache.maven.project.MavenProject;
import org.codehaus.plexus.util.xml.Xpp3Dom;
import org.eclipse.aether.RepositorySystem;
import org.eclipse.aether.RepositorySystemSession;
import org.eclipse.aether.artifact.DefaultArtifact;
import org.eclipse.aether.collection.CollectRequest;
import org.eclipse.aether.graph.Exclusion;
import org.eclipse.aether.resolution.ArtifactResult;
import org.eclipse.aether.resolution.DependencyRequest;
import org.eclipse.aether.resolution.DependencyResolutionException;
import org.eclipse.aether.resolution.DependencyResult;
import org.eclipse.aether.util.artifact.JavaScopes;

/**
 * How maven-compiler-plugin compiles a module, read from the effective model: each execution's own configuration, which
 * Maven has merged the plugin's into, then the property a parameter names, then the plugin's default. An execution plan
 * would say the same and download every plugin of the build to do so.
 */
final class Compiles {
    static final String COMPILER = "org.apache.maven.plugins:maven-compiler-plugin";

    private final MavenProject project;
    private final Plugin plugin;
    private final Map<String, String> userProperties;

    /** {@code userProperties} are the command line's (and .mvn/maven.config's), which win over the project's own. */
    Compiles(MavenProject project, Map<String, String> userProperties) {
        this.project = project;
        this.userProperties = userProperties;
        this.plugin = project.getBuild() == null ? null : project.getBuild().getPluginsAsMap().get(COMPILER);
    }

    /** A compile beside the module's main one, of folders of its own: a multi-release jar's {@code src/main/java9}. */
    record Extra(String name, List<String> roots, String output, Compiler settings, Targets.Requirement jdk) {
    }

    /** The folders the main or test compile is given in place of the project's own; null where it names none. */
    List<String> roots(boolean test) {
        List<String> roots = list(main(test), "compileSourceRoots");
        return roots.isEmpty() ? null : roots.stream().map(root -> Targets.absolute(project, root)).toList();
    }

    /** The compile of the module's main or test sources; its processors resolved by {@code processors}, null for none. */
    Compiler of(boolean test, Processors processors) {
        PluginExecution execution = main(test);
        return settings(execution, test, processors);
    }

    /** The other main compiles that name folders the main one does not have. One that compiles the same folder again, for a
     * newer Java, adds nothing an editor can show: the main compile owns the file. */
    List<Extra> extras(Processors processors) {
        List<Extra> extras = new ArrayList<>();
        PluginExecution main = main(false);
        if (plugin == null || main == null) {
            return extras;
        }
        for (PluginExecution execution : plugin.getExecutions()) {
            if (execution == main || !runs(execution, "compile") || "only".equals(value(execution, "proc", "maven.compiler.proc"))) {
                continue;
            }
            List<String> roots = new ArrayList<>();
            for (String root : list(execution, "compileSourceRoots")) {
                String path = Targets.absolute(project, root);
                if (project.getCompileSourceRoots().stream().noneMatch(own -> new File(own).equals(new File(path)))) {
                    roots.add(path);
                }
            }
            if (!roots.isEmpty()) {
                extras.add(new Extra(execution.getId(), roots, output(execution), settings(execution, false, processors), jdk(execution)));
            }
        }
        return extras;
    }

    private String output(PluginExecution execution) {
        String named = text(child(execution, "outputDirectory"));
        if (named != null) {
            return Targets.absolute(project, named);
        }
        String release = value(execution, "release", "maven.compiler.release");
        String main = project.getBuild().getOutputDirectory();
        return release != null && Boolean.parseBoolean(text(child(execution, "multiReleaseOutput")))
                ? new File(main, "META-INF/versions/" + release).getPath() : main;
    }

    /** Maven's own execution of the goal, else the first the build declares. */
    private PluginExecution main(boolean test) {
        if (plugin == null) {
            return null;
        }
        String goal = test ? "testCompile" : "compile";
        PluginExecution first = null;
        for (PluginExecution execution : plugin.getExecutions()) {
            if (!runs(execution, goal)) {
                continue;
            }
            if (execution.getId().equals("default-" + goal)) {
                return execution;
            }
            if (first == null && !"only".equals(value(execution, "proc", "maven.compiler.proc"))) {
                first = execution;
            }
        }
        return first;
    }

    /** Whether the build itself names the Java its main sources are compiled for. */
    boolean namesLevel() {
        PluginExecution main = main(false);
        return first(value(main, "release", "maven.compiler.release"), value(main, "target", "maven.compiler.target"),
                value(main, "source", "maven.compiler.source")) != null;
    }

    private static boolean runs(PluginExecution execution, String goal) {
        return execution.getGoals().contains(goal) && !"none".equals(execution.getPhase());
    }

    private Compiler settings(PluginExecution execution, boolean test, Processors processors) {
        Compiler settings = new Compiler();
        settings.source = test ? first(value(execution, "testSource", "maven.compiler.testSource"), value(execution, "source", "maven.compiler.source"))
                : value(execution, "source", "maven.compiler.source");
        settings.target = test ? first(value(execution, "testTarget", "maven.compiler.testTarget"), value(execution, "target", "maven.compiler.target"))
                : value(execution, "target", "maven.compiler.target");
        settings.release = test ? first(value(execution, "testRelease", "maven.compiler.testRelease"), value(execution, "release", "maven.compiler.release"))
                : value(execution, "release", "maven.compiler.release");
        if (settings.release == null) {
            settings.source = first(settings.source, defaultLevel());
            settings.target = first(settings.target, defaultLevel());
        }
        settings.preview = Boolean.parseBoolean(value(execution, "enablePreview", "maven.compiler.enablePreview"));
        settings.parameters = Boolean.parseBoolean(value(execution, "parameters", "maven.compiler.parameters"));
        settings.encoding = first(value(execution, "encoding", "encoding"), property("project.build.sourceEncoding"));
        settings.includes = list(execution, test ? "testIncludes" : "includes");
        settings.excludes = list(execution, test ? "testExcludes" : "excludes");
        settings.arguments = arguments(execution, test);
        settings.proc = value(execution, "proc", "maven.compiler.proc");
        settings.processors = list(execution, "annotationProcessors");
        settings.generated = first(value(execution, test ? "generatedTestSourcesDirectory" : "generatedSourcesDirectory", null),
                new File(project.getBuild().getDirectory(), test ? "generated-test-sources/test-annotations" : "generated-sources/annotations").getPath());
        settings.generated = Targets.absolute(project, settings.generated);
        Xpp3Dom paths = child(execution, "annotationProcessorPaths");
        if (paths != null && paths.getChildCount() > 0) {
            settings.processorPath = processors.resolve(project, paths,
                    Boolean.parseBoolean(text(child(execution, "annotationProcessorPathsUseDepMgmt"))));
        }
        return settings;
    }

    /** What the main or test compile's own {@code jdkToolchain} asks for; null where it has none, and the module's JDK compiles. */
    Targets.Requirement jdk(boolean test) {
        return jdk(main(test));
    }

    private static Targets.Requirement jdk(PluginExecution execution) {
        return Targets.requirement(child(execution, "jdkToolchain"));
    }

    private static List<String> arguments(PluginExecution execution, boolean test) {
        List<String> arguments = new ArrayList<>();
        // The plugin's order: the map, the one argument, then the list.
        Xpp3Dom map = test && child(execution, "testCompilerArguments") != null ? child(execution, "testCompilerArguments") : child(execution, "compilerArguments");
        if (map != null) {
            for (Xpp3Dom entry : map.getChildren()) {
                arguments.add(entry.getName().startsWith("-") ? entry.getName() : "-" + entry.getName());
                if (entry.getValue() != null && !entry.getValue().isBlank()) {
                    if (entry.getName().startsWith("A") || entry.getName().startsWith("-A")) {
                        arguments.set(arguments.size() - 1, arguments.get(arguments.size() - 1) + "=" + entry.getValue().strip());
                    } else {
                        arguments.add(entry.getValue().strip());
                    }
                }
            }
        }
        String one = test ? first(text(child(execution, "testCompilerArgument")), text(child(execution, "compilerArgument"))) : text(child(execution, "compilerArgument"));
        if (one != null) {
            arguments.add(one);
        }
        arguments.addAll(list(execution, test && child(execution, "testCompilerArgs") != null ? "testCompilerArgs" : "compilerArgs"));
        return arguments;
    }

    /** The level a compile that names none has, by the plugin's version. */
    private String defaultLevel() {
        String version = plugin == null ? null : plugin.getVersion();
        if (version == null || version.startsWith("4.")) {
            return null;
        }
        String[] parts = version.split("[.-]");
        int major = number(parts, 0);
        int minor = number(parts, 1);
        return major < 3 || minor < 8 ? "1.5" : minor < 9 ? "1.6" : minor < 11 ? "1.7" : "1.8";
    }

    private static int number(String[] parts, int at) {
        try {
            return at < parts.length ? Integer.parseInt(parts[at]) : 0;
        } catch (NumberFormatException word) {
            return 0;
        }
    }

    private String value(PluginExecution execution, String name, String property) {
        return first(text(child(execution, name)), property == null ? null : property(property));
    }

    private String property(String name) {
        return first(clean(userProperties.get(name)), clean(project.getProperties().getProperty(name)));
    }

    private static List<String> list(PluginExecution execution, String name) {
        List<String> values = new ArrayList<>();
        Xpp3Dom list = child(execution, name);
        if (list != null) {
            for (Xpp3Dom item : list.getChildren()) {
                String value = text(item);
                if (value != null) {
                    values.add(value);
                }
            }
        }
        return values;
    }

    private static Xpp3Dom child(PluginExecution execution, String name) {
        return execution != null && execution.getConfiguration() instanceof Xpp3Dom configuration ? configuration.getChild(name) : null;
    }

    private static String text(Xpp3Dom element) {
        return element == null ? null : clean(element.getValue());
    }

    /** A value as written, or null for a blank one and one whose expression the model left as it was. */
    private static String clean(String value) {
        return value == null || value.isBlank() || value.contains("${") ? null : value.strip();
    }

    private static String first(String... values) {
        for (String value : values) {
            if (value != null) {
                return value;
            }
        }
        return null;
    }

    /** Resolves what {@code annotationProcessorPaths} names, with its dependencies, as the plugin does. */
    static final class Processors {
        private final RepositorySystem repositories;
        private final RepositorySystemSession session;
        private final Map<String, List<String>> known;
        private final Consumer<String> problem;

        /** {@code known} keeps what was resolved, as the modules of a build mostly share one processor path. */
        Processors(RepositorySystem repositories, RepositorySystemSession session, Map<String, List<String>> known, Consumer<String> problem) {
            this.repositories = repositories;
            this.session = session;
            this.known = known;
            this.problem = problem;
        }

        List<String> resolve(MavenProject project, Xpp3Dom paths, boolean managedToo) {
            CollectRequest collect = new CollectRequest();
            collect.setRepositories(project.getRemoteProjectRepositories());
            for (Xpp3Dom path : paths.getChildren()) {
                String group = text(path.getChild("groupId"));
                String artifact = text(path.getChild("artifactId"));
                String classifier = first(text(path.getChild("classifier")), "");
                String type = first(text(path.getChild("type")), "jar");
                String version = first(text(path.getChild("version")), managed(project, group, artifact, classifier, type));
                if (group == null || artifact == null || version == null) {
                    problem.accept("annotation processor " + group + ":" + artifact + " has no version");
                    continue;
                }
                List<Exclusion> exclusions = new ArrayList<>();
                Xpp3Dom excluded = path.getChild("exclusions");
                if (excluded != null) {
                    for (Xpp3Dom one : excluded.getChildren()) {
                        exclusions.add(new Exclusion(first(text(one.getChild("groupId")), "*"), first(text(one.getChild("artifactId")), "*"), "*", "*"));
                    }
                }
                collect.addDependency(new org.eclipse.aether.graph.Dependency(new DefaultArtifact(group, artifact, classifier, type, version),
                        JavaScopes.RUNTIME, false, exclusions));
            }
            if (managedToo && project.getDependencyManagement() != null) {
                project.getDependencyManagement().getDependencies()
                        .forEach(managed -> collect.addManagedDependency(RepositoryUtils.toDependency(managed, session.getArtifactTypeRegistry())));
            }
            StringBuilder named = new StringBuilder();
            for (org.eclipse.aether.graph.Dependency dependency : collect.getDependencies()) {
                named.append(dependency).append(' ');
                dependency.getExclusions().forEach(e -> named.append('-').append(e.getGroupId()).append(':').append(e.getArtifactId()).append(' '));
            }
            String key = named + " " + collect.getManagedDependencies() + " " + collect.getRepositories();
            if (known.containsKey(key)) {
                return known.get(key);
            }
            DependencyResult resolved;
            try {
                resolved = repositories.resolveDependencies(session, new DependencyRequest(collect, null));
            } catch (DependencyResolutionException failure) {
                problem.accept("annotation processors: " + failure.getMessage());
                resolved = failure.getResult();
            }
            List<String> files = new ArrayList<>();
            if (resolved != null) {
                for (ArtifactResult one : resolved.getArtifactResults()) {
                    if (one.isResolved() && one.getArtifact().getFile() != null) {
                        files.add(one.getArtifact().getFile().getPath());
                    }
                }
            }
            known.put(key, files);
            return files;
        }

        /** The version dependencyManagement, or a dependency, gives a processor named without one. */
        private static String managed(MavenProject project, String group, String artifact, String classifier, String type) {
            List<Dependency> known = new ArrayList<>();
            if (project.getDependencyManagement() != null) {
                known.addAll(project.getDependencyManagement().getDependencies());
            }
            known.addAll(project.getDependencies());
            for (Dependency dependency : known) {
                if (dependency.getGroupId().equals(group) && dependency.getArtifactId().equals(artifact)
                        && first(clean(dependency.getClassifier()), "").equals(classifier) && first(clean(dependency.getType()), "jar").equals(type)) {
                    return dependency.getVersion();
                }
            }
            return null;
        }
    }

    /** The protocol's compiler settings, as JSON field names. */
    static final class Compiler {
        String source;
        String target;
        String release;
        boolean preview;
        boolean parameters;
        String encoding;
        List<String> includes = List.of();
        List<String> excludes = List.of();
        List<String> arguments = List.of();
        String proc;
        List<String> processorPath;
        List<String> processors = List.of();
        String generated;
    }
}
