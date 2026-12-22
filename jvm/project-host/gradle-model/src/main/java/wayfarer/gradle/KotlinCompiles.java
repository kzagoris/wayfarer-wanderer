package wayfarer.gradle;

import java.io.File;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import org.gradle.api.Plugin;
import org.gradle.api.Project;
import org.gradle.api.Task;
import org.gradle.api.file.ConfigurableFileCollection;
import org.gradle.api.file.Directory;
import org.gradle.api.file.FileCollection;
import org.gradle.api.file.FileSystemLocationProperty;
import org.gradle.api.file.SourceDirectorySet;
import org.gradle.api.internal.provider.ProviderInternal;
import org.gradle.api.provider.Provider;
import org.gradle.api.tasks.SourceSet;
import org.gradle.api.tasks.TaskProvider;
import org.gradle.api.tasks.compile.JavaCompile;

/**
 * How a Kotlin compile task compiles, read of the task as the build configured it: its {@code compilerOptions} (the plugin's
 * settings since 1.8), or the {@code kotlinOptions} before them, and the files it is given. All by the names of its getters, as
 * the plugin is the build's own, of whatever version it has, and none of it is on this class's path. The task is never run: what
 * only a task's run settles is not read, and said to be. Whatever goes wrong in it, of the plugin's classes too, leaves an option or
 * the compile unread and the import as it was. No other class names this one's, so a build with no Kotlin does not load it.
 */
final class KotlinCompiles {
    /** What the plugin names each setting, by the name it has in the answer. */
    private static final String[][] SETTINGS = {
        {"languageVersion", "getLanguageVersion"}, {"apiVersion", "getApiVersion"}, {"jvmTarget", "getJvmTarget"}, {"moduleName", "getModuleName"},
        {"jdkHome", "getJdkHome"}, {"jdkRelease", "getJdkRelease"}, {"noJdk", "getNoJdk"}, {"noStdlib", "getNoStdlib"}, {"noReflect", "getNoReflect"},
        {"javaParameters", "getJavaParameters"}, {"progressive", "getProgressiveMode"}, {"jvmDefault", "getJvmDefault"},
        {"allWarningsAsErrors", "getAllWarningsAsErrors"}, {"optIn", "getOptIn"}, {"arguments", "getFreeCompilerArgs"},
    };

    /** The most entries of a list, the longest value of one and the most characters of the lists together that are collected: the protocol's
     * (Protocol.MOST_ENTRIES and those beside it), whose record holds whatever is told to them again. */
    private static final int MOST_ENTRIES = 2_000;
    private static final int LONGEST_VALUE = 32 * 1024;
    private static final int LONGEST_LISTS = 1024 * 1024;

    private final Map<String, Object> result = new LinkedHashMap<>();
    private final Map<String, String> origins = new LinkedHashMap<>();
    private final List<String> unread = new ArrayList<>();
    private int length;

    private KotlinCompiles() {
    }

    /**
     * Puts how {@code task} compiles {@code set} in its {@code compilation}, and what of it could not be read, and why. Plugins of the
     * compiler that are not to be had are the project's problem too, as its processors are: they may be there the next time. What
     * writes the set's sources is asked {@code later}, once the project's tasks have been made for the rest of the model.
     */
    static void read(Project project, Task task, SourceSet set, String path, Map<String, Object> compilation, List<String> problems, List<Runnable> later) {
        KotlinCompiles read = new KotlinCompiles();
        try {
            read.settings(project, task, set);
        } catch (Exception | LinkageError failure) {
            compilation.put("unknown", "task " + path + ": its settings could not be read (" + why(failure) + ")");
            return;
        }
        compilation.put("kotlin", read.result);
        read.tell(path, compilation);
        if ("unknown".equals(read.origins.get("pluginClasspath"))) {
            problems.add("task " + path + ": the plugins of its Kotlin compiler could not be resolved");
        }
        later.add(() -> {
            read.put("generated", () -> read.generated(project, set));
            read.tell(path, compilation);
        });
    }

    private void tell(String path, Map<String, Object> compilation) {
        result.put("origins", origins.isEmpty() ? null : origins);
        compilation.put("unknown", unread.isEmpty() ? null : "task " + path + ": " + String.join("; ", unread));
    }

    private void settings(Project project, Task task, SourceSet set) {
        put("pluginVersion", () -> version(project));
        Object options = null;
        boolean isNew = false;
        String failed = null;
        try {
            options = get(task, "getCompilerOptions");
            isNew = options != null;
            options = isNew ? options : get(task, "getKotlinOptions");
        } catch (Absent older) {
            try {
                options = get(task, "getKotlinOptions");
            } catch (Exception | LinkageError none) {
                failed = why(none);
            }
        } catch (Exception | LinkageError unready) {
            failed = why(unready);
        }
        for (String[] setting : SETTINGS) {
            String name = setting[0];
            if (options == null) {
                unread(name, failed == null ? "it is not there" : failed);
                continue;
            }
            Object from = options;
            boolean always = isNew && (name.equals("noStdlib") || name.equals("noReflect"));
            put(name, () -> {
                if (always && method(from, setting[1]) == null) {
                    // The plugin leaves the build no say: both are always given, the libraries being the build's dependencies.
                    origins.put(name, "inferred");
                    return true;
                }
                Object said = value(get(from, setting[1]));
                return name.equals("optIn") || name.equals("arguments") ? strings(said) : said(said);
            });
        }
        put("pluginClasspath", () -> files(get(task, "getPluginClasspath")));
        put("pluginOptions", () -> pluginOptions(value(get(task, "getPluginOptions"))));
        put("friends", () -> friends(files(get(task, "getFriendPaths"))));
        result.put("generated", null);
        put("javaOutputs", () -> javaOutputs(project, set));
        result.put("origin", "effective");
        jvmDefault(project);
    }

    /**
     * The plugin of Gradle's own scripts, {@code kotlin-dsl}, has the Kotlin plugin take an {@code -Xjvm-default} of the arguments out and put
     * a mode of its own in its place, by its version, where the build has set none (KotlinCompile.overrideXJvmDefaultInPresenceOfKotlinDslPlugin).
     * A {@code -jvm-default} among the arguments, as that plugin itself gives one, is read after it and stands.
     */
    private void jvmDefault(Project project) {
        Object arguments = result.get("arguments");
        boolean argued = arguments == null ? "unknown".equals(origins.get("arguments"))
                : ((List<?>) arguments).stream().anyMatch(argument -> String.valueOf(argument).startsWith("-Xjvm-default"))
                        && ((List<?>) arguments).stream().noneMatch(argument -> String.valueOf(argument).startsWith("-jvm-default"));
        if (argued && result.get("jvmDefault") == null && !"unknown".equals(origins.get("jvmDefault")) && project.getPluginManager().hasPlugin("org.gradle.kotlin.kotlin-dsl")) {
            unread("jvmDefault", "the kotlin-dsl plugin rewrites it");
        }
    }

    private interface Reading {
        Object read() throws Exception;
    }

    /** A setting the plugin does not have. */
    private static final class Absent extends Exception {
        private static final long serialVersionUID = 1;

        Absent(String getter) {
            super(getter, null, false, false);
        }
    }

    /** Why something is not read, in words of this class's. */
    private static final class Unread extends Exception {
        private static final long serialVersionUID = 1;

        Unread(String why) {
            super(why, null, false, false);
        }
    }

    private void put(String name, Reading reading) {
        result.put(name, null);
        try {
            result.put(name, reading.read());
        } catch (Absent unsupported) {
            origins.put(name, "unsupported");
        } catch (Exception | LinkageError unready) {
            unread(name, why(unready));
        }
    }

    private void unread(String name, String why) {
        result.put(name, null);
        origins.put(name, "unknown");
        unread.add("its " + name + (why.startsWith("has ") ? " " + why + ", which is not read" : " could not be read (" + why + ")"));
    }

    /** What went wrong by the type of it alone: the build's words may have anything in them, a secret among the rest. */
    private static String why(Throwable failure) {
        Throwable cause = failure instanceof InvocationTargetException && failure.getCause() != null ? failure.getCause() : failure;
        return cause instanceof Unread ? cause.getMessage() : cause.getClass().getSimpleName();
    }

    /** The version of the build's Kotlin plugin, which each of its plugins says. */
    private static String version(Project project) throws Exception {
        for (Plugin<?> plugin : project.getPlugins()) {
            for (Class<?> type : types(plugin.getClass())) {
                if (type.getName().equals("org.jetbrains.kotlin.gradle.plugin.KotlinBasePlugin")) {
                    return String.valueOf(get(plugin, "getPluginVersion"));
                }
            }
        }
        throw new IllegalStateException();
    }

    /** What a part of a setting says, which is there: without the getter it is not the plugin that lacks a setting, but this that cannot read it. */
    private static Object part(Object target, String getter) throws Exception {
        Method method = method(target, getter);
        if (method == null) {
            throw new Unread("it is of a form that is not known");
        }
        return method.invoke(target);
    }

    private static Object get(Object target, String getter) throws Exception {
        Method method = method(target, getter);
        if (method == null) {
            throw new Absent(getter);
        }
        return method.invoke(target);
    }

    /** A getter as a public type has it: what implements the plugin's interfaces is mostly not public. */
    private static Method method(Object target, String getter) {
        for (Class<?> type : types(target.getClass())) {
            if (Modifier.isPublic(type.getModifiers())) {
                try {
                    return type.getMethod(getter);
                } catch (NoSuchMethodException other) {
                    // Another of its types may have it.
                }
            }
        }
        return null;
    }

    private static Set<Class<?>> types(Class<?> type) {
        Set<Class<?>> types = new LinkedHashSet<>();
        for (Class<?> one = type; one != null; one = one.getSuperclass()) {
            types.add(one);
            for (Class<?> declared : one.getInterfaces()) {
                types.addAll(types(declared));
            }
        }
        return types;
    }

    /** What a provider has now. One of what a task makes is not asked: its computation, which is the build's, may read what is not there yet. */
    private static Object value(Object said) throws Unread {
        if (!(said instanceof Provider)) {
            return said;
        }
        if (isMade((Provider<?>) said)) {
            throw new Unread("a task of the build makes it");
        }
        return ((Provider<?>) said).getOrNull();
    }

    /** Whether a provider's value is by a task, as Gradle's own graph of its providers says; no where this Gradle does not tell. */
    private static boolean isMade(Provider<?> provider) {
        boolean[] made = {false};
        try {
            ((ProviderInternal<?>) provider).getProducer().visitProducerTasks(task -> made[0] = true);
        } catch (LinkageError | ClassCastException other) {
            return false;
        }
        return made[0];
    }

    /** A setting as the compiler's command line has it: the plugin's own types each know their word there. */
    private static Object said(Object value) throws Exception {
        if (value == null || value instanceof Boolean || value instanceof String) {
            return value;
        }
        for (String getter : Arrays.asList("getVersion", "getTarget", "getCompilerArgument")) {
            if (value instanceof Enum && method(value, getter) != null) {
                return String.valueOf(get(value, getter));
            }
        }
        return value.toString();
    }

    /** Takes one more of a list's entries, {@code size} characters long, or refuses the list as longer than is read. */
    private void take(List<?> list, int size) throws Unread {
        if (list.size() >= MOST_ENTRIES) {
            throw new Unread("has more than " + MOST_ENTRIES + " entries");
        }
        if (size > LONGEST_VALUE) {
            throw new Unread("has an entry longer than " + LONGEST_VALUE + " characters");
        }
        length += size;
        if (length > LONGEST_LISTS) {
            length -= size;
            throw new Unread("has more characters than are read of all its lists, " + LONGEST_LISTS);
        }
    }

    private List<String> strings(Object list) throws Unread {
        if (list == null) {
            return null;
        }
        List<String> strings = new ArrayList<>();
        for (Object one : (Iterable<?>) list) {
            String string = String.valueOf(one);
            take(strings, string.length());
            strings.add(string);
        }
        return strings;
    }

    /** The files a collection names, there yet or not: asking for them builds none, nor what would make them. */
    private List<String> files(Object collection) throws Unread {
        if (collection == null) {
            return null;
        }
        refuseMade(collection);
        List<String> paths = new ArrayList<>();
        for (File file : (FileCollection) collection) {
            take(paths, file.getAbsolutePath().length());
            paths.add(file.getAbsolutePath());
        }
        return paths;
    }

    /**
     * Refuses a collection that has the build work a file out of what a task makes ({@code from(task.map { File(it.said.readText()) })}), which
     * asking for its files would run. A task's own output is no such: where that goes is the build's to say, and is known before it is
     * there. Looked for in what a collection was given, and not in what a closure among that would give.
     */
    private static void refuseMade(Object source) throws Unread {
        if (source instanceof ConfigurableFileCollection) {
            for (Object one : ((ConfigurableFileCollection) source).getFrom()) {
                refuseMade(one);
            }
        } else if (source instanceof Provider && !(source instanceof TaskProvider) && !(source instanceof FileSystemLocationProperty)
                && !source.getClass().getSimpleName().startsWith("FlatMap") && isMade((Provider<?>) source)) {
            throw new Unread("a task of the build makes it");
        }
    }

    /** Each by its file alone: which set's classes it is, the outputs of the build's compiles tell. */
    private static List<Object> friends(List<String> paths) {
        if (paths == null) {
            return null;
        }
        List<Object> friends = new ArrayList<>();
        for (String path : paths) {
            Map<String, Object> friend = new LinkedHashMap<>();
            friend.put("path", path);
            friend.put("target", null);
            friends.add(friend);
        }
        return friends;
    }

    /** The options of the compiler's plugins in the order the task gives them: each plugin's together, as they were added. */
    private List<Object> pluginOptions(Object said) throws Exception {
        if (said == null) {
            return null;
        }
        Map<String, List<Object>> byPlugin = new LinkedHashMap<>();
        List<Object> all = new ArrayList<>();
        for (Object config : said instanceof Iterable ? (Iterable<?>) said : Collections.singletonList(said)) {
            Map<?, ?> options = (Map<?, ?>) part(config, method(config, "allOptions") != null ? "allOptions" : "getSubpluginOptionsByPluginId");
            for (Map.Entry<?, ?> of : options.entrySet()) {
                String plugin = String.valueOf(of.getKey());
                for (Object option : (Iterable<?>) of.getValue()) {
                    Map<String, Object> one = new LinkedHashMap<>();
                    one.put("plugin", plugin);
                    one.put("key", String.valueOf(part(option, "getKey")));
                    one.put("value", String.valueOf(part(option, "getValue")));
                    take(all, plugin.length() + ((String) one.get("key")).length() + ((String) one.get("value")).length());
                    all.add(one);
                    byPlugin.computeIfAbsent(plugin, id -> new ArrayList<>()).add(one);
                }
            }
        }
        all.clear();
        byPlugin.values().forEach(all::addAll);
        return all;
    }

    /**
     * The set's Kotlin folders that a task writes, by the tasks the build names for them and wherever they are, and those of its kapt task,
     * which the compile is given by itself. A folder is not one for being below the build's. Not told where a task the build
     * names does not say what it writes, and a folder is not another's.
     */
    private List<String> generated(Project project, SourceSet set) throws Exception {
        Set<String> folders = new LinkedHashSet<>();
        Object kotlin = set.getExtensions().findByName("kotlin");
        if (kotlin instanceof SourceDirectorySet) {
            List<Path> written = new ArrayList<>();
            boolean untold = false;
            for (Task writer : ((SourceDirectorySet) kotlin).getBuildDependencies().getDependencies(null)) {
                try {
                    for (File output : writer.getOutputs().getFiles()) {
                        written.add(output.getAbsoluteFile().toPath());
                    }
                } catch (RuntimeException unready) {
                    untold = true;
                }
            }
            for (File folder : ((SourceDirectorySet) kotlin).getSrcDirs()) {
                Path root = folder.getAbsoluteFile().toPath();
                if (written.stream().anyMatch(output -> root.startsWith(output) || output.startsWith(root))) {
                    folders.add(root.toString());
                } else if (untold) {
                    throw new Unread("a task that writes sources does not say where");
                }
            }
        }
        String kapt = set.getTaskName("kapt", "kotlin");
        Task task = project.getTasks().getNames().contains(kapt) ? project.getTasks().getByName(kapt) : null;
        if (task != null && types(task.getClass()).stream().anyMatch(type -> type.getName().equals("org.jetbrains.kotlin.gradle.internal.KaptTask"))) {
            for (String getter : Arrays.asList("getDestinationDir", "getKotlinSourcesDestinationDir")) {
                // The task's own outputs, whose places are known before it runs.
                Object folder = part(task, getter);
                folder = folder instanceof Provider ? ((Provider<?>) folder).getOrNull() : folder;
                if (folder != null) {
                    folders.add((folder instanceof Directory ? ((Directory) folder).getAsFile() : (File) folder).getAbsolutePath());
                }
            }
        }
        return strings(folders);
    }

    /** Where the set's Java is compiled to, which the Kotlin beside it is compiled together with. */
    private static List<String> javaOutputs(Project project, SourceSet set) {
        Task java = project.getTasks().getByName(set.getCompileJavaTaskName());
        Directory classes = ((JavaCompile) java).getDestinationDirectory().getOrNull();
        return classes == null ? null : Collections.singletonList(classes.getAsFile().getAbsolutePath());
    }
}
