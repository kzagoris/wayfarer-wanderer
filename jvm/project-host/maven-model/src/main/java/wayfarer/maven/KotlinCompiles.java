package wayfarer.maven;

import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.StringReader;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;
import org.apache.maven.model.Plugin;
import org.apache.maven.model.PluginExecution;
import org.apache.maven.project.MavenProject;
import org.codehaus.plexus.util.xml.Xpp3Dom;
import org.codehaus.plexus.util.xml.Xpp3DomBuilder;
import org.codehaus.plexus.util.xml.pull.XmlPullParserException;
import org.eclipse.aether.RepositorySystemSession;
import org.eclipse.aether.artifact.DefaultArtifact;
import org.eclipse.aether.repository.LocalArtifactRequest;

/**
 * How kotlin-maven-plugin compiles a module, read from the effective model as {@link Compiles} reads the Java compiler's: an
 * execution's configuration, which Maven has merged the plugin's into, then the property a parameter names, then what the
 * plugin takes for one that is not given. Which parameters this version of the plugin has, its own descriptor says, where the local
 * repository has the plugin. A module without the plugin loads nothing of this.
 */
final class KotlinCompiles {
    private static final String UNKNOWN = "unknown";
    private static final String UNSUPPORTED = "unsupported";
    private static final String INFERRED = "inferred";

    /** The compiler's plugins that a build names shortly, by the id the compiler has of each: those of the extensions in Kotlin's own
     * kotlin-maven-allopen, -noarg, -sam-with-receiver, -serialization and -power-assert, which name the same from 2.2.20 to 2.4.21. */
    private static final Map<String, String> PLUGIN_IDS = Map.of("all-open", "org.jetbrains.kotlin.allopen", "spring", "org.jetbrains.kotlin.allopen",
            "no-arg", "org.jetbrains.kotlin.noarg", "jpa", "org.jetbrains.kotlin.noarg", "sam-with-receiver", "org.jetbrains.kotlin.samWithReceiver",
            "kotlinx-serialization", "org.jetbrains.kotlinx.serialization", "power-assert", "org.jetbrains.kotlin.powerassert");

    /** The most entries of a list that are read, as many as the protocol writes (Protocol.MOST_ENTRIES). */
    private static final int MOST_ENTRIES = 2_000;

    /** An option as the plugin takes one: {@code all-open:annotation=example.Open}. */
    private static final Pattern OPTION = Pattern.compile("([^:]+):([^=]+)=(.*)");

    /** The longest descriptor of the plugin that is read, many times what one is. */
    private static final int LONGEST_DESCRIPTOR = 4 * 1024 * 1024;

    private final MavenProject project;
    private final Plugin plugin;
    private final Map<String, String> userProperties;
    private final Compiles.Processors processors;
    private final RepositorySystemSession session;
    /** What the plugin's descriptor says by its version, as a build's modules mostly share one. */
    private final Map<String, Descriptor> known;

    KotlinCompiles(MavenProject project, Plugin plugin, Map<String, String> userProperties, Compiles.Processors processors, RepositorySystemSession session,
            Map<String, Descriptor> known) {
        this.project = project;
        this.plugin = plugin;
        this.userProperties = userProperties;
        this.processors = processors;
        this.session = session;
        this.known = known;
    }

    /** What an execution compiles with, what of it could not be read and why (null for nothing), and the JDK it asks for. */
    record Read(Kotlin kotlin, String unknown, Targets.Requirement jdk) {
    }

    /** One of an execution's answers in the making: its settings, and what is said of them. */
    private final class Reading {
        final PluginExecution execution;
        final Map<String, String> origins = new LinkedHashMap<>();
        final List<String> unread = new ArrayList<>();

        Reading(PluginExecution execution) {
            this.execution = execution;
        }

        <T> T unread(String name, String why) {
            origins.put(name, UNKNOWN);
            unread.add("its " + name + " " + why);
            return null;
        }

        <T> T inferred(String name, T value) {
            origins.put(name, INFERRED);
            return value;
        }

        boolean isUnread(String name) {
            return UNKNOWN.equals(origins.get(name));
        }

        /** A word of the model as it is; null of one that names a property nobody sets, which is told of the option it is for. */
        private String known(String name, String word) {
            return word.contains("${") ? unread(name, "names a property that is not set") : word;
        }

        /** A parameter as the build gives it; null for none, and for one that cannot be read, which is told. */
        String value(String name, String property) {
            Boolean has = has(name);
            if (Boolean.FALSE.equals(has)) {
                origins.put(name, UNSUPPORTED);
                return null;
            }
            // An empty element is one that is not there: Maven puts the parameter's property, or its default, in its place.
            String value = Compiles.first(given(Compiles.child(execution, name)), property == null ? null : property(property));
            if (value != null && has == null) {
                return unread(name, descriptor() == Descriptor.UNREADABLE ? "is given, and the plugin's own descriptor, which says whether it has it, could not be read"
                        : "is given, and whether this version of the plugin has it is not known");
            }
            return value == null ? null : known(name, value);
        }

        Boolean flag(String name, String property) {
            String value = value(name, property);
            return value == null ? null : Boolean.valueOf(value);
        }

        /**
         * A list as the build gives it, an empty one too; null for none. It is said to be of {@code option}, which it may be a part of.
         * One given as a text and no elements is what Maven makes of that: apart at its commas, and nothing taken off a part.
         */
        List<String> list(String name, String option) {
            Xpp3Dom list = Compiles.child(execution, name);
            if (list == null) {
                return null;
            }
            List<String> values = new ArrayList<>();
            String text = list.getChildCount() > 0 ? null : list.getValue();
            if (text != null && !text.isBlank()) {
                if (known(option, text) == null) {
                    return null;
                }
                for (int from = 0; from <= text.length() && values.size() <= MOST_ENTRIES;) {
                    int to = text.indexOf(',', from) < 0 ? text.length() : text.indexOf(',', from);
                    values.add(text.substring(from, to));
                    from = to + 1;
                }
            }
            for (int at = 0; at < list.getChildCount() && values.size() <= MOST_ENTRIES; at++) {
                String value = list.getChild(at).getValue() == null ? "" : list.getChild(at).getValue().strip();
                if (known(option, value) == null) {
                    return null;
                }
                values.add(value);
            }
            return values.size() > MOST_ENTRIES ? unread(option, "has more than " + MOST_ENTRIES + " entries, which is not read") : values;
        }
    }

    Read of(PluginExecution execution, boolean test, List<String> javaOutputs) {
        Reading reading = new Reading(execution);
        Kotlin kotlin = new Kotlin();
        kotlin.pluginVersion = plugin.getVersion();
        kotlin.languageVersion = reading.value("languageVersion", "kotlin.compiler.languageVersion");
        kotlin.apiVersion = reading.value("apiVersion", "kotlin.compiler.apiVersion");
        kotlin.moduleName = reading.value("moduleName", null);
        if (kotlin.moduleName == null && !reading.isUnread("moduleName")) {
            // Of tests too: the plugin has a name for theirs, and does not use it.
            kotlin.moduleName = reading.inferred("moduleName", project.getArtifactId());
        }
        kotlin.jdkHome = reading.value("jdkHome", "kotlin.compiler.jdkHome");
        kotlin.jdkRelease = reading.value("jdkRelease", "kotlin.compiler.jdkRelease");
        kotlin.jvmTarget = reading.value("jvmTarget", "kotlin.compiler.jvmTarget");
        if (kotlin.jvmTarget == null && !reading.isUnread("jvmTarget")) {
            jvmTarget(kotlin, reading);
        }
        kotlin.javaParameters = reading.flag("javaParameters", "kotlin.compiler.javaParameters");
        // The plugin always leaves the library to the module's dependencies, and has no setting for these: an argument alone says them.
        kotlin.noStdlib = reading.inferred("noStdlib", true);
        for (String argued : List.of("noJdk", "noReflect", "progressive", "jvmDefault", "allWarningsAsErrors", "optIn")) {
            reading.origins.put(argued, UNSUPPORTED);
        }
        kotlin.arguments = reading.list("args", "arguments");
        if (!plugin.getDependencies().isEmpty()) {
            kotlin.pluginClasspath = processors.resolve(project, plugin);
            if (kotlin.pluginClasspath == null) {
                reading.unread("pluginClasspath", "could not be resolved");
            }
        }
        kotlin.pluginOptions = pluginOptions(reading);
        // What the plugin gives the compiler, whatever set an execution of the goal compiles.
        kotlin.friends = test ? reading.inferred("friends", List.of(new Friend(project.getBuild().getOutputDirectory(), null))) : null;
        kotlin.generated = generated(test);
        if (kotlin.generated != null) {
            reading.origins.put("generated", INFERRED);
        }
        kotlin.javaOutputs = javaOutputs;
        if (javaOutputs != null) {
            reading.origins.put("javaOutputs", "effective");
        }
        Targets.Requirement jdk = null;
        if (kotlin.jdkHome == null && Compiles.child(execution, "jdkToolchain") != null && !Boolean.FALSE.equals(has("jdkToolchain"))) {
            jdk = Compiles.jdk(execution);
        }
        kotlin.origins = reading.origins;
        return new Read(kotlin, reading.unread.isEmpty() ? null : String.join("; ", reading.unread), jdk);
    }

    /**
     * The target of a compile that names none: the release it names; else, where the plugin is one of Maven's extensions and works
     * defaults out, the Java compiler's release or target; else the compiler's own, which has been one from Kotlin 1.5 to 2.5.
     */
    private void jvmTarget(Kotlin kotlin, Reading reading) {
        if (kotlin.jdkRelease != null) {
            kotlin.jvmTarget = reading.inferred("jvmTarget", kotlin.jdkRelease);
            return;
        }
        if (reading.isUnread("jdkRelease")) {
            reading.unread("jvmTarget", "is by its jdkRelease");
            return;
        }
        if (plugin.isExtensions() && isTargetFree()) {
            Boolean smart = isSmart();
            String release = javas("release", "maven.compiler.release");
            String level = target(release != null ? release : javas("target", "maven.compiler.target"));
            if (smart == null && level != null) {
                reading.unread("jvmTarget", "is not known, as whether this version of the plugin takes the Java compiler's is not");
                return;
            }
            if (smart != null && smart && level != null) {
                kotlin.jvmTarget = reading.inferred("jvmTarget", level);
                if (release != null) {
                    kotlin.jdkRelease = reading.inferred("jdkRelease", level);
                }
                return;
            }
        }
        Boolean since = isAtLeast(1, 5);
        Boolean until = isAtLeast(2, 6);
        if (since == null || until == null) {
            reading.unread("jvmTarget", "is the compiler's own, whose version is not known");
        } else if (since && !until) {
            kotlin.jvmTarget = reading.inferred("jvmTarget", "1.8");
        }
    }

    /** Whether the plugin works defaults out as one of Maven's extensions, by a class of its own, unless told not to; null where that is not known. */
    private Boolean isSmart() {
        String told = property("kotlin.smart.defaults.enabled");
        if (told != null && !Boolean.parseBoolean(told)) {
            return false;
        }
        if (descriptor() == Descriptor.UNREADABLE) {
            return null;
        }
        return descriptor() != Descriptor.ABSENT ? Boolean.valueOf(descriptor().smart) : since2420();
    }

    /** Whether no execution of the plugin, nor a property, names a target or release, as one that does stops the plugin's defaults for all. */
    private boolean isTargetFree() {
        List<Object> configurations = new ArrayList<>();
        configurations.add(plugin.getConfiguration());
        plugin.getExecutions().forEach(execution -> configurations.add(execution.getConfiguration()));
        return !project.getProperties().containsKey("kotlin.compiler.jvmTarget") && !project.getProperties().containsKey("kotlin.compiler.jdkRelease")
                && configurations.stream().noneMatch(one -> one instanceof Xpp3Dom dom && (dom.getChild("jvmTarget") != null || dom.getChild("jdkRelease") != null));
    }

    /**
     * What the Java compiler's plugin is given, as the Kotlin plugin looks for it (KotlinLifecycleParticipant.getPluginConfigOrProperty):
     * in its own configuration, no execution's, then a property of the project's. The command line's it does not ask for, so none is here.
     */
    private String javas(String name, String property) {
        Plugin compiler = project.getBuild().getPluginsAsMap().get(Compiles.COMPILER);
        Object configuration = compiler == null ? null : compiler.getConfiguration();
        String own = configuration instanceof Xpp3Dom dom ? given(dom.getChild(name)) : null;
        String told = own != null ? own : project.getProperties().getProperty(property);
        return told == null || told.isBlank() ? null : told.strip();
    }

    /** A Java level as Kotlin has it as a target; null for one it has none for. */
    private static String target(String level) {
        if (level == null) {
            return null;
        }
        if (level.equals("8") || level.equals("1.8")) {
            return "1.8";
        }
        try {
            return Integer.parseInt(level) < 9 ? null : level;
        } catch (NumberFormatException other) {
            return null;
        }
    }

    /**
     * The options of the compiler's plugins, in the plugin's order: what each of those named adds of itself, then the build's
     * own. Not known where one is named that is not known here, as only it says what it adds and what the compiler calls it.
     */
    private List<PluginOption> pluginOptions(Reading reading) {
        List<String> names = reading.list("compilerPlugins", "pluginOptions");
        List<String> given = reading.isUnread("pluginOptions") ? null : reading.list("pluginOptions", "pluginOptions");
        if (reading.isUnread("pluginOptions") || names == null && given == null) {
            return null;
        }
        // The plugin's own map, so its order.
        Map<String, String> loaded = new HashMap<>();
        for (String name : names == null ? List.<String>of() : names) {
            if (!PLUGIN_IDS.containsKey(name)) {
                // Which one, it says in the build: a name may be anything there.
                return reading.unread("pluginOptions", "are not known, as only a compiler plugin that it names, and is none of Kotlin's own, says what it adds to them");
            }
            loaded.put(name, PLUGIN_IDS.get(name));
            if (name.equals("jpa") && !Boolean.FALSE.equals(since2420())) {
                if (since2420() == null) {
                    return reading.unread("pluginOptions", "are not known, as what the compiler plugin jpa adds to them in this version is not");
                }
                loaded.put("all-open", PLUGIN_IDS.get("all-open"));
            }
        }
        List<PluginOption> options = new ArrayList<>();
        loaded.forEach((name, id) -> {
            if (name.equals("spring") || name.equals("jpa")) {
                options.add(new PluginOption(id, "preset", name));
            }
            if (name.equals("jpa") && Boolean.TRUE.equals(since2420())) {
                // Its entities are opened too.
                options.add(new PluginOption(PLUGIN_IDS.get("all-open"), "preset", name));
            }
        });
        for (String option : given == null ? List.<String>of() : given) {
            Matcher parts = OPTION.matcher(option);
            if (!parts.matches() || !loaded.containsKey(parts.group(1))) {
                return reading.unread("pluginOptions", parts.matches() ? "are of a compiler plugin the build does not name" : "have one that is not plugin:key=value");
            }
            options.add(new PluginOption(loaded.get(parts.group(1)), parts.group(2), parts.group(3)));
        }
        return options;
    }

    /** Where the plugin's own annotation processing writes sources, if the build runs it; null where it does not. */
    private List<String> generated(boolean test) {
        String goal = test ? "test-kapt" : "kapt";
        String set = test ? "test" : "compile";
        if (plugin.getExecutions().stream().noneMatch(execution -> execution.getGoals().contains(goal) && !"none".equals(execution.getPhase()))) {
            return null;
        }
        File target = new File(project.getBuild().getDirectory(), "generated-sources");
        return List.of(new File(target, "kapt/" + set).getPath(), new File(target, "kaptKotlin/" + set).getPath());
    }

    private String property(String name) {
        return Compiles.first(filled(userProperties.get(name)), filled(project.getProperties().getProperty(name)));
    }

    private static String given(Xpp3Dom element) {
        return element == null ? null : filled(element.getValue());
    }

    private static String filled(String value) {
        return value == null || value.isBlank() ? null : value.strip();
    }

    /** Whether the plugin has a parameter; null where that is not known. */
    private Boolean has(String name) {
        Descriptor descriptor = descriptor();
        if (descriptor != Descriptor.ABSENT && descriptor != Descriptor.UNREADABLE) {
            return descriptor.parameters.contains(name);
        }
        // Without its descriptor: it has always had the others, and these by its version, where nothing is wrong with the jar that would say.
        return !name.equals("jdkRelease") && !name.equals("jdkToolchain") ? Boolean.TRUE : descriptor == Descriptor.UNREADABLE ? null : since2420();
    }

    /** Whether the plugin has what was not in 2.2.20 and was in 2.4.20; null for a version in between, and for one that is not known. */
    private Boolean since2420() {
        return Boolean.TRUE.equals(isAtLeast(2, 4, 20)) ? Boolean.TRUE : Boolean.FALSE.equals(isAtLeast(2, 2, 21)) ? Boolean.FALSE : null;
    }

    /** What the plugin's jar says of it: the names of its compile goal's parameters, and whether it works out defaults as one of Maven's extensions. */
    static final class Descriptor {
        /** The local repository has no such jar. */
        static final Descriptor ABSENT = new Descriptor(Set.of(), false);
        /** The jar is there, and what is in it could not be read. */
        static final Descriptor UNREADABLE = new Descriptor(Set.of(), false);

        final Set<String> parameters;
        final boolean smart;

        Descriptor(Set<String> parameters, boolean smart) {
            this.parameters = parameters;
            this.smart = smart;
        }

        static Descriptor of(File jar) {
            if (jar == null || !jar.isFile()) {
                return ABSENT;
            }
            Set<String> names = new HashSet<>();
            try (ZipFile zip = new ZipFile(jar)) {
                ZipEntry descriptor = zip.getEntry("META-INF/maven/plugin.xml");
                if (descriptor == null) {
                    return UNREADABLE;
                }
                byte[] read;
                try (InputStream in = zip.getInputStream(descriptor)) {
                    read = in.readNBytes(LONGEST_DESCRIPTOR + 1);
                }
                if (read.length > LONGEST_DESCRIPTOR) {
                    return UNREADABLE;
                }
                for (Xpp3Dom mojo : Xpp3DomBuilder.build(new StringReader(new String(read, StandardCharsets.UTF_8))).getChild("mojos").getChildren("mojo")) {
                    if (mojo.getChild("goal") != null && "compile".equals(mojo.getChild("goal").getValue()) && mojo.getChild("parameters") != null) {
                        for (Xpp3Dom parameter : mojo.getChild("parameters").getChildren("parameter")) {
                            names.add(parameter.getChild("name").getValue());
                        }
                    }
                }
                return names.isEmpty() ? UNREADABLE
                        : new Descriptor(names, zip.getEntry("org/jetbrains/kotlin/maven/KotlinLifecycleParticipant$JvmTargetResolution.class") != null);
            } catch (IOException | XmlPullParserException | RuntimeException unreadable) {
                return UNREADABLE;
            }
        }
    }

    private Descriptor descriptor() {
        return known.computeIfAbsent(String.valueOf(plugin.getVersion()), version -> Descriptor.of(session.getLocalRepositoryManager().find(session,
                new LocalArtifactRequest(new DefaultArtifact(plugin.getGroupId(), plugin.getArtifactId(), "", "jar", version), List.of(), null)).getFile()));
    }

    /** Whether the plugin is of this version or a later one; null for a version whose numbers do not tell. */
    private Boolean isAtLeast(int... version) {
        String[] parts = String.valueOf(plugin.getVersion()).split("[.-]");
        for (int at = 0; at < version.length; at++) {
            int part;
            try {
                part = at < parts.length ? Integer.parseInt(parts[at]) : 0;
            } catch (NumberFormatException word) {
                return null;
            }
            if (part != version[at]) {
                return part > version[at];
            }
        }
        return true;
    }

    /** An option of a compiler plugin, by the id the compiler has of the plugin. */
    record PluginOption(String plugin, String key, String value) {
        /** Without any of it, as the protocol's. */
        @Override
        public String toString() {
            return "PluginOption[withheld]";
        }
    }

    /** What the compile sees the internal declarations of, as the protocol's. */
    record Friend(String path, Targets.Reference target) {
    }

    /** The protocol's Kotlin settings, as JSON field names. */
    static final class Kotlin {
        String pluginVersion;
        String languageVersion;
        String apiVersion;
        String jvmTarget;
        String moduleName;
        String jdkHome;
        String jdkRelease;
        Boolean noJdk;
        Boolean noStdlib;
        Boolean noReflect;
        Boolean javaParameters;
        Boolean progressive;
        String jvmDefault;
        Boolean allWarningsAsErrors;
        List<String> optIn;
        List<String> arguments;
        List<String> pluginClasspath;
        List<PluginOption> pluginOptions;
        List<Friend> friends;
        List<String> generated;
        List<String> javaOutputs;
        final String origin = "declared";
        Map<String, String> origins;
    }
}
