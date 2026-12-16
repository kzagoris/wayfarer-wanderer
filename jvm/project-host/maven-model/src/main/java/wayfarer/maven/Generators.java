package wayfarer.maven;

import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.jar.JarFile;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Stream;
import java.util.zip.ZipEntry;
import org.apache.maven.model.Plugin;
import org.apache.maven.model.PluginExecution;
import org.apache.maven.project.MavenProject;
import org.codehaus.plexus.util.xml.Xpp3Dom;
import org.codehaus.plexus.util.xml.Xpp3DomBuilder;
import org.codehaus.plexus.util.xml.pull.XmlPullParserException;
import org.eclipse.aether.RepositorySystemSession;

/**
 * The plugin goals that write a module's sources: those that run in the phases for it. A goal's phase is the execution's, else
 * the one the plugin gives it, read from the plugin's jar where the local repository has it, or from its code where it is a
 * module of the same build. Nothing is downloaded for it: a plugin that is in neither place is left out.
 */
final class Generators {
    private static final Set<String> MAIN = Set.of("generate-sources", "process-sources");
    private static final Set<String> TEST = Set.of("generate-test-sources", "process-test-sources");
    /** Plugins that name folders, or work on files, in those phases and write no source. */
    private static final Set<String> NONE = Set.of("build-helper-maven-plugin", "maven-resources-plugin", "maven-enforcer-plugin",
            "maven-source-plugin", "maven-checkstyle-plugin", "spotless-maven-plugin", "license-maven-plugin", "maven-toolchains-plugin");
    private static final Pattern MOJO = Pattern.compile("@Mojo\\s*\\(([^)]*)\\)", Pattern.DOTALL);
    private static final Pattern NAME = Pattern.compile("\\bname\\s*=\\s*\"([^\"]+)\"");
    private static final Pattern PHASE = Pattern.compile("\\bdefaultPhase\\s*=\\s*(?:LifecyclePhase\\s*\\.\\s*)?(\\w+)");

    private final List<MavenProject> projects;
    private final RepositorySystemSession session;
    private final Map<String, Map<String, String>> known;

    /** {@code known} keeps each plugin's phases, as the modules of a build mostly share their plugins. */
    Generators(List<MavenProject> projects, RepositorySystemSession session, Map<String, Map<String, String>> known) {
        this.projects = projects;
        this.session = session;
        this.known = known;
    }

    List<Targets.Generator> of(MavenProject project, boolean test) {
        Set<String> phases = test ? TEST : MAIN;
        List<String> producers = new ArrayList<>();
        for (Plugin plugin : project.getBuildPlugins()) {
            if (NONE.contains(plugin.getArtifactId())) {
                continue;
            }
            for (PluginExecution execution : plugin.getExecutions()) {
                for (String goal : execution.getGoals()) {
                    String phase = execution.getPhase() != null ? execution.getPhase() : phases(plugin).get(goal);
                    String producer = plugin.getArtifactId() + ":" + goal;
                    if (phase != null && phases.contains(phase) && !producers.contains(producer)) {
                        producers.add(producer);
                    }
                }
            }
        }
        return producers.isEmpty() ? List.of() : List.of(new Targets.Generator(
                new File(project.getBuild().getDirectory(), test ? "generated-test-sources" : "generated-sources").getPath(), producers));
    }

    private Map<String, String> phases(Plugin plugin) {
        return known.computeIfAbsent(plugin.getKey() + ":" + plugin.getVersion(), key -> {
            for (MavenProject project : projects) {
                if (project.getGroupId().equals(plugin.getGroupId()) && project.getArtifactId().equals(plugin.getArtifactId())) {
                    return ofCode(project);
                }
            }
            return plugin.getVersion() == null || session == null || session.getLocalRepository() == null ? Map.of() : ofJar(session.getLocalRepository().getBasedir().toPath()
                    .resolve(plugin.getGroupId().replace('.', '/')).resolve(plugin.getArtifactId()).resolve(plugin.getVersion())
                    .resolve(plugin.getArtifactId() + "-" + plugin.getVersion() + ".jar"));
        });
    }

    private static Map<String, String> ofJar(Path jar) {
        Map<String, String> phases = new HashMap<>();
        if (!Files.isRegularFile(jar)) {
            return phases;
        }
        try (JarFile file = new JarFile(jar.toFile())) {
            ZipEntry descriptor = file.getEntry("META-INF/maven/plugin.xml");
            if (descriptor == null) {
                return phases;
            }
            try (InputStream text = file.getInputStream(descriptor)) {
                Xpp3Dom mojos = Xpp3DomBuilder.build(text, "UTF-8").getChild("mojos");
                for (Xpp3Dom mojo : mojos == null ? new Xpp3Dom[0] : mojos.getChildren("mojo")) {
                    if (mojo.getChild("goal") != null && mojo.getChild("phase") != null) {
                        phases.put(mojo.getChild("goal").getValue(), mojo.getChild("phase").getValue());
                    }
                }
            }
        } catch (IOException | XmlPullParserException unreadable) {
            System.err.println("wayfarer maven: could not read " + jar + ": " + unreadable);
        }
        return phases;
    }

    private static Map<String, String> ofCode(MavenProject plugin) {
        Map<String, String> phases = new HashMap<>();
        for (String root : plugin.getCompileSourceRoots()) {
            if (!Files.isDirectory(Path.of(root))) {
                continue;
            }
            try (Stream<Path> files = Files.walk(Path.of(root))) {
                for (Path file : files.filter(path -> path.toString().endsWith(".java")).toList()) {
                    Matcher mojo = MOJO.matcher(Files.readString(file));
                    while (mojo.find()) {
                        Matcher name = NAME.matcher(mojo.group(1));
                        Matcher phase = PHASE.matcher(mojo.group(1));
                        if (name.find() && phase.find()) {
                            phases.put(name.group(1), phase.group(1).toLowerCase(java.util.Locale.ROOT).replace('_', '-'));
                        }
                    }
                }
            } catch (IOException | java.io.UncheckedIOException unreadable) {
                System.err.println("wayfarer maven: could not read the plugin in " + root + ": " + unreadable);
            }
        }
        return phases;
    }
}
