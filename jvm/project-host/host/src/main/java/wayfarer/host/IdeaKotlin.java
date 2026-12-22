package wayfarer.host;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.w3c.dom.Element;

/**
 * How IntelliJ compiles a module's Kotlin, as its project files say: the module's Kotlin facet where that has settings of its own,
 * else the project's {@code .idea/kotlinc.xml}. A setting is one of the compiler's arguments by IntelliJ's name of it, written as an
 * {@code option} or, in a facet since its version 5, in a list for each type. What neither file says is not there: the defaults are of the
 * IntelliJ that builds the project, which its files do not name. What a file has in a form that is not IntelliJ's is not read, and said to be.
 */
final class IdeaKotlin {
    /** IntelliJ's names of what it keeps, by the protocol's. The compiler takes the newer of two that say one thing. */
    private static final Map<String, List<String>> NAMES = Map.of("progressive", List.of("progressiveMode"), "jvmDefault", List.of("jvmDefaultStable", "jvmDefault"),
            "pluginClasspath", List.of("pluginClasspaths"), "friends", List.of("friendPaths"));

    private static final Pattern PLUGIN_OPTION = Pattern.compile("plugin:([^:]*):([^=]*)=(.*)", Pattern.DOTALL);

    /** What a path variable of IntelliJ's is called. What stands between two dollars in another form may be anything of an argument's. */
    private static final Pattern VARIABLE = Pattern.compile("[A-Z][A-Z0-9_]{0,63}");

    /** What is there, and not in a form that IntelliJ writes. */
    private static final Object MALFORMED = new Object();

    /** The settings of a project or a facet by IntelliJ's names: each a word, a list or {@link #MALFORMED}. */
    private record Named(Map<String, Object> arguments) {
        /** Without them: one may be a secret. */
        @Override
        public String toString() {
            return "Named[" + arguments.size() + " withheld]";
        }
    }

    /** What a compile of Kotlin has, and what of it could not be read and why; null for nothing. */
    record Read(Protocol.KotlinCompiler kotlin, String unknown) {
    }

    private final IdeaEvaluator.Macros macros;
    /** Null where the project's file could not be read. */
    private final Named project;

    private IdeaKotlin(IdeaEvaluator.Macros macros, Named project) {
        this.macros = macros;
        this.project = project;
    }

    static IdeaKotlin of(Path root, IdeaEvaluator.Macros macros) {
        Map<String, Object> arguments = new LinkedHashMap<>();
        Path file = root.resolve(".idea").resolve("kotlinc.xml");
        if (Files.isRegularFile(file)) {
            try {
                for (Element component : IdeaEvaluator.children(IdeaEvaluator.load(file).getDocumentElement(), "component")) {
                    switch (component.getAttribute("name")) {
                        case "KotlinCommonCompilerArguments", "Kotlin2JvmCompilerArguments" -> arguments.putAll(arguments(component));
                        case "KotlinCompilerSettings" -> keep(arguments, component, ADDITIONAL);
                        case "KotlinJpsPluginSettings" -> keep(arguments, component, VERSION);
                        default -> {
                            // Of another of Kotlin's targets.
                        }
                    }
                }
            } catch (Problems.Problem unreadable) {
                return new IdeaKotlin(macros, null);
            }
        }
        return new IdeaKotlin(macros, new Named(arguments));
    }

    private static final String ADDITIONAL = "additionalArguments";
    private static final String VERSION = "version";

    /** Keeps the one setting that is asked for of an element. */
    private static void keep(Map<String, Object> to, Element of, String name) {
        Object said = arguments(of).get(name);
        if (said != null) {
            to.put(name, said);
        }
    }

    /** The version of Kotlin the project is built with, as its settings for that alone name it; null for none. */
    String version() {
        return project != null && project.arguments.get(VERSION) instanceof String version && !version.isBlank() ? version.strip() : null;
    }

    /**
     * What a module's main or test Kotlin is compiled with. {@code facet} is the configuration of its Kotlin facet, null for none.
     * Tests see the internal declarations of their own module's main classes, {@code main}, as IntelliJ has it, and of nothing else.
     */
    Read read(Element facet, Path moduleFolder, Protocol.Friend main, List<Protocol.SourceItem> sources, String javaOutput) {
        Named named = project;
        boolean namesModules = false;
        if (facet != null) {
            String platform = facet.getAttribute("allPlatforms").isEmpty() ? facet.getAttribute("platform") : facet.getAttribute("allPlatforms");
            if (!platform.isEmpty() && !platform.contains("JVM")) {
                return new Read(null, "its Kotlin facet is not for the JVM");
            }
            // By its version alone: one without is an empty one, which IntelliJ takes the project's settings for.
            String form = facet.getAttribute("version");
            Boolean isProjects = form.isEmpty() || !facet.hasAttribute("useProjectSettings") ? Boolean.TRUE : flag(facet.getAttribute("useProjectSettings"));
            if (form.equals("1")) {
                return new Read(null, "its Kotlin facet is of an older form, which is not read");
            }
            if (!List.of("", "2", "3", "4", "5").contains(form)) {
                return new Read(null, "its Kotlin facet is of a form that is not known");
            }
            if (isProjects == null) {
                return new Read(null, "its Kotlin facet does not say whether it has settings of its own");
            }
            if (!isProjects) {
                Map<String, Object> arguments = new LinkedHashMap<>();
                IdeaEvaluator.children(facet, "compilerArguments").forEach(one -> arguments.putAll(arguments(one)));
                IdeaEvaluator.children(facet, "compilerSettings").forEach(one -> keep(arguments, one, ADDITIONAL));
                named = new Named(arguments);
            }
            namesModules = IdeaEvaluator.children(facet, "additionalVisibleModuleNames").stream().anyMatch(names -> !IdeaEvaluator.children(names, "friend").isEmpty());
        }
        if (named == null) {
            return new Read(null, "the project's Kotlin settings, .idea/kotlinc.xml, could not be read");
        }
        return new Reading(named, moduleFolder).read(main, namesModules, sources, javaOutput);
    }

    private final class Reading {
        private final Named named;
        private final Path folder;
        private final Map<String, String> origins = new LinkedHashMap<>();
        private final List<String> unread = new ArrayList<>();

        Reading(Named named, Path folder) {
            this.named = named;
            this.folder = folder;
        }

        Read read(Protocol.Friend main, boolean namesModules, List<Protocol.SourceItem> sources, String javaOutput) {
            List<String> given = list("friends");
            List<Protocol.Friend> friends = given == null ? null : new ArrayList<>(given.stream().map(path -> new Protocol.Friend(path, null)).toList());
            if (namesModules) {
                friends = unread("friends", "are of modules its Kotlin facet names, which is not read");
            } else if (main != null && !"unknown".equals(origins.get("friends"))) {
                friends = friends == null ? new ArrayList<>() : friends;
                friends.add(0, main);
                origins.put("friends", "inferred");
            }
            List<String> generated = sources.stream().filter(source -> source.generated() && !"resources".equals(source.kind())).map(Protocol.SourceItem::uri).toList();
            if (javaOutput != null) {
                origins.put("javaOutputs", "effective");
            }
            Protocol.KotlinCompiler kotlin = new Protocol.KotlinCompiler(pluginVersion(), text("languageVersion"), text("apiVersion"), text("jvmTarget"), text("moduleName"),
                    text("jdkHome"), text("jdkRelease"), flag("noJdk"), flag("noStdlib"), flag("noReflect"), flag("javaParameters"), flag("progressive"),
                    text("jvmDefault"), flag("allWarningsAsErrors"), list("optIn"), free(), list("pluginClasspath"), pluginOptions(), friends,
                    generated.isEmpty() ? null : generated, javaOutput == null ? null : List.of(javaOutput), "declared", origins.isEmpty() ? null : origins);
            return new Read(kotlin, unread.isEmpty() ? null : String.join("; ", unread));
        }

        /** The project's, whatever settings a module has. */
        private String pluginVersion() {
            Object said = project == null ? MALFORMED : project.arguments.get(VERSION);
            return said == null || said instanceof String ? version() : unread("pluginVersion", "could not be read");
        }

        private Object said(String name) {
            for (String theirs : NAMES.getOrDefault(name, List.of(name))) {
                if (named.arguments.get(theirs) != null) {
                    return named.arguments.get(theirs);
                }
            }
            return null;
        }

        private String text(String name) {
            return text(name, said(name));
        }

        private String text(String name, Object said) {
            return said == null ? null : said instanceof String value ? expanded(name, value) : unread(name, "is not in a form that is known");
        }

        private Boolean flag(String name) {
            Object said = said(name);
            Boolean flag = said instanceof String value ? IdeaKotlin.flag(value) : null;
            return said == null || flag != null ? flag : unread(name, "is neither true nor false");
        }

        private List<String> list(String name) {
            return list(name, said(name));
        }

        private List<String> list(String name, Object said) {
            if (said == null) {
                return null;
            }
            if (!(said instanceof List<?> values)) {
                return unread(name, "is not in a form that is known");
            }
            if (values.size() > Protocol.MOST_ENTRIES) {
                return unread(name, "has more than " + Protocol.MOST_ENTRIES + " entries, which is not read");
            }
            List<String> found = new ArrayList<>();
            for (Object value : values) {
                String text = expanded(name, (String) value);
                if (text == null) {
                    return null;
                }
                found.add(text);
            }
            return found;
        }

        /** The arguments none of the settings is: those IntelliJ keeps in a list, language features among them, then the line a person writes. */
        private List<String> free() {
            List<String> arguments = null;
            for (String theirs : List.of("freeArgs", "internalArgs", ADDITIONAL)) {
                Object said = named.arguments.get(theirs);
                if (said == null) {
                    continue;
                }
                String line = theirs.equals(ADDITIONAL) ? text("arguments", said) : null;
                List<String> more = theirs.equals(ADDITIONAL) ? line == null ? null : split(line) : list("arguments", said);
                if (more == null) {
                    return null;
                }
                arguments = arguments == null ? new ArrayList<>() : arguments;
                arguments.addAll(more);
            }
            return arguments;
        }

        private List<Protocol.PluginOption> pluginOptions() {
            List<String> given = list("pluginOptions");
            if (given == null) {
                return null;
            }
            List<Protocol.PluginOption> options = new ArrayList<>();
            for (String option : given) {
                Matcher parts = PLUGIN_OPTION.matcher(option);
                if (!parts.matches()) {
                    return unread("pluginOptions", "have one that is not plugin:id:key=value");
                }
                options.add(new Protocol.PluginOption(parts.group(1), parts.group(2), parts.group(3)));
            }
            return options;
        }

        /** A value with its path variables filled in; null of one that names a variable nobody set, which is told, by name where it has one. */
        private String expanded(String name, String value) {
            List<String> unset = new ArrayList<>();
            String text = macros.text(value, folder, unset);
            return unset.isEmpty() ? text : unread(name, "could not be read, as "
                    + (VARIABLE.matcher(unset.get(0)).matches() ? "path variable " + unset.get(0) : "a path variable") + " is not set");
        }

        private <T> T unread(String name, String why) {
            if (!"unknown".equals(origins.put(name, "unknown"))) {
                unread.add("its " + name + " " + why);
            }
            return null;
        }
    }

    /** A word that IntelliJ's reader of its XML takes for one of the two; null for another. */
    private static Boolean flag(String word) {
        return switch (word.strip().toLowerCase(java.util.Locale.ROOT)) {
            case "true", "on", "1", "yes" -> Boolean.TRUE;
            case "false", "off", "0", "no" -> Boolean.FALSE;
            default -> null;
        };
    }

    /**
     * What an element names, as IntelliJ's serializers write it: an {@code option} each, with a value or a list, and without either for one
     * that is null; or a list for each type ({@code stringArguments}, {@code flagArguments}, {@code arrayArguments}), with the free
     * arguments and the language features beside them. A list is one where it is empty too.
     */
    private static Map<String, Object> arguments(Element of) {
        Map<String, Object> arguments = new LinkedHashMap<>();
        for (Element option : IdeaEvaluator.children(of, "option")) {
            List<Element> lists = new ArrayList<>(IdeaEvaluator.children(option, "array"));
            lists.addAll(IdeaEvaluator.children(option, "list"));
            if (!lists.isEmpty()) {
                List<Element> entries = IdeaEvaluator.children(lists.get(0), "option");
                arguments.put(option.getAttribute("name"), entries.stream().allMatch(one -> one.hasAttribute("value")) ? entries.stream().map(one -> one.getAttribute("value")).toList() : MALFORMED);
            } else if (option.hasAttribute("value")) {
                arguments.put(option.getAttribute("name"), option.getAttribute("value"));
            } else if (option.getElementsByTagName("*").getLength() > 0 || !option.getTextContent().isBlank()) {
                arguments.put(option.getAttribute("name"), MALFORMED);
            }
        }
        for (String[] typed : new String[][] {{"stringArguments", "stringArg"}, {"flagArguments", "flagArg"}}) {
            for (Element group : IdeaEvaluator.children(of, typed[0])) {
                IdeaEvaluator.children(group, typed[1]).forEach(one -> arguments.put(one.getAttribute("name"), one.hasAttribute("arg") ? one.getAttribute("arg") : MALFORMED));
            }
        }
        for (Element group : IdeaEvaluator.children(of, "arrayArguments")) {
            for (Element one : IdeaEvaluator.children(group, "arrayArg")) {
                List<Element> lists = IdeaEvaluator.children(one, "args");
                arguments.put(one.getAttribute("name"), lists.isEmpty() ? List.of() : entries(lists.get(0), "arg"));
            }
        }
        for (String[] listed : new String[][] {{"freeArgs", "freeArg"}, {"internalArgs", "internalArg"}}) {
            IdeaEvaluator.children(of, listed[0]).forEach(list -> arguments.put(listed[0], entries(list, listed[1])));
        }
        return arguments;
    }

    /** The texts of a list's elements; {@link #MALFORMED} of a list that has words of its own and none of them. */
    private static Object entries(Element list, String name) {
        List<Element> entries = IdeaEvaluator.children(list, name);
        return entries.isEmpty() && !list.getTextContent().isBlank() ? MALFORMED : entries.stream().map(one -> one.getTextContent().strip()).toList();
    }

    /** A line of arguments as IntelliJ takes it apart: at its spaces but for those in quotes, and one all in quotes without them. No more than one over what is read of any list. */
    static List<String> split(String line) {
        List<String> arguments = new ArrayList<>();
        StringBuilder one = new StringBuilder();
        char quote = 0;
        for (int at = 0; at <= line.length() && arguments.size() <= Protocol.MOST_ENTRIES; at++) {
            char c = at < line.length() ? line.charAt(at) : ' ';
            if (at == line.length() || quote == 0 && Character.isWhitespace(c)) {
                if (!one.isEmpty()) {
                    String argument = one.toString();
                    arguments.add(argument.length() > 1 && argument.startsWith("\"") && argument.endsWith("\"")
                            ? argument.substring(1, argument.length() - 1).replace("\\\"", "\"") : argument);
                    one.setLength(0);
                }
                continue;
            }
            if ((c == '"' || c == '\'') && (at == 0 || line.charAt(at - 1) != '\\')) {
                quote = quote == 0 ? c : quote == c ? 0 : quote;
            }
            one.append(c);
        }
        return arguments;
    }
}
