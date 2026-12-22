package wayfarer.gradle;

import java.io.File;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.gradle.api.Action;
import org.gradle.api.Project;
import org.gradle.api.artifacts.Configuration;
import org.gradle.api.artifacts.Dependency;
import org.gradle.api.artifacts.ProjectDependency;
import org.gradle.api.artifacts.component.ProjectComponentIdentifier;
import org.gradle.api.artifacts.result.ResolvedComponentResult;
import org.gradle.api.artifacts.result.ResolvedVariantResult;
import org.gradle.api.file.FileSystemLocation;
import org.gradle.api.invocation.Gradle;
import org.gradle.api.plugins.ExtraPropertiesExtension;
import org.gradle.api.provider.Provider;

/**
 * The variants of a build's Android modules, and the one of each that is read. The Android plugin tells them only to who asks as it
 * is applied; which is read ({@link VariantChoice}) is settled for the whole build once every project is evaluated, as a library's is the one
 * Gradle resolves for the module that uses it. Of a variant that is not read no more is asked than its name and which modules it says it uses.
 * All by the names of the plugin's getters, as {@link KotlinCompiles} reads Kotlin's, and loaded only where that plugin is applied.
 */
final class AndroidVariants implements VariantChoice.Module {
    /** The system property with the variant the import asks for. */
    private static final String REQUESTED = "wayfarer.android.variant";
    /** The system property with why what is asked for is no variant's name. */
    private static final String UNREAD = "wayfarer.android.variant.unread";
    /** The system property with the projects whose scripts fail, which are there with none: so with no plugin, and nothing they use (GradleEvaluator.UNCONFIGURED). */
    private static final String UNCONFIGURED = "wayfarer.unconfigured";
    /** What the Kotlin server goes by where a build or its environment asks for a variant. */
    private static final String PREFERRED = "lsp.android.variant", PREFERRED_THERE = "LSP_ANDROID_VARIANT";
    private static final String KEY = "wayfarer.android.variants";
    /** The most variants of a module: more are a build made to have them, and none is read. */
    private static final int MOST = 2000;

    /** The build's modules by path, in the order the plugin was applied, and how many projects are to be done before they are settled. */
    private static final class Build {
        final Map<String, AndroidVariants> modules = Collections.synchronizedMap(new LinkedHashMap<>());
        int watched;
    }

    private final Project project;
    private final boolean application;
    private final Map<String, Object> variants = Collections.synchronizedMap(new LinkedHashMap<>());
    private Object components;
    private String unread;
    private VariantChoice.Chosen chosen;
    private List<String> boot;
    private String unknown = "it was not asked for";
    private String sdk;
    /** Why something else that is told is not known, by the name it is told by. */
    private final Map<String, String> lost = new LinkedHashMap<>();

    private AndroidVariants(Project project, boolean application) {
        this.project = project;
        this.application = application;
    }

    /** The module's variants; null for one with no Android plugin that this knows. */
    static AndroidVariants of(Project project) {
        ExtraPropertiesExtension extra = project.getRootProject().getExtensions().getExtraProperties();
        return extra.has(KEY) ? ((Build) extra.get(KEY)).modules.get(project.getPath()) : null;
    }

    private static Build build(Project project) {
        // Projects may be configured at the same time.
        synchronized (AndroidVariants.class) {
            ExtraPropertiesExtension extra = project.getRootProject().getExtensions().getExtraProperties();
            if (!extra.has(KEY)) {
                extra.set(KEY, new Build());
            }
            return (Build) extra.get(KEY);
        }
    }

    /** Asks for the variants of a module whose plugin is being applied. Whatever goes wrong is told of the module, and the build goes on. */
    static void watch(Project project, boolean application) {
        Build build = build(project);
        AndroidVariants module = new AndroidVariants(project, application);
        if (build.modules.putIfAbsent(project.getPath(), module) != null) {
            return;
        }
        try {
            module.components = project.getExtensions().findByName("androidComponents");
            if (module.components == null) {
                throw new KotlinCompiles.Absent("androidComponents");
            }
            Object all = KotlinCompiles.get(KotlinCompiles.get(module.components, "selector"), "all");
            Action<Object> found = variant -> {
                try {
                    if (module.variants.size() == MOST) {
                        throw new KotlinCompiles.Unread("it has more than " + MOST);
                    }
                    module.variants.put(String.valueOf(KotlinCompiles.get(variant, "getName")), variant);
                } catch (Exception | LinkageError failure) {
                    module.unread = "its variants could not be read (" + KotlinCompiles.why(failure) + ")";
                }
            };
            onVariants(module.components).invoke(module.components, all, found);
        } catch (KotlinCompiles.Absent older) {
            module.unread = "this version of the Android plugin does not tell its variants";
        } catch (Exception | LinkageError failure) {
            module.unread = "its variants could not be asked for (" + KotlinCompiles.why(failure) + ")";
        }
        // After what the build's own scripts do once all are evaluated, as far as that can be told: resolving comes last.
        project.afterEvaluate(evaluated -> {
            int own;
            synchronized (build) {
                own = ++build.watched;
            }
            Gradle gradle = project.getGradle();
            gradle.projectsEvaluated(done -> {
                boolean last;
                synchronized (build) {
                    last = own == build.watched;
                }
                if (last) {
                    settle(build, gradle);
                }
            });
        });
    }

    private static Method onVariants(Object components) throws KotlinCompiles.Absent {
        for (Class<?> type : KotlinCompiles.types(components.getClass())) {
            for (Method method : type.getMethods()) {
                if (Modifier.isPublic(type.getModifiers()) && method.getName().equals("onVariants") && method.getParameterCount() == 2
                        && method.getParameterTypes()[1] == Action.class) {
                    return method;
                }
            }
        }
        throw new KotlinCompiles.Absent("onVariants");
    }

    /** Selects of every module of the build. {@code gradle} is the build's: one that another includes does not say so of a variant that is that one's. */
    private static void settle(Build build, Gradle gradle) {
        List<AndroidVariants> modules = new ArrayList<>(build.modules.values());
        for (AndroidVariants module : modules) {
            module.boot();
        }
        Map<String, VariantChoice.Chosen> chosen;
        try {
            VariantChoice.Asked asked = asked(gradle.getRootProject());
            String left = gradle.getParent() == null ? System.getProperty(UNCONFIGURED) : null;
            List<String> failed = left == null || left.isEmpty() ? Collections.emptyList() : Arrays.asList(left.split(","));
            chosen = VariantChoice.of(modules, asked, gradle.getParent() == null || asked != null && asked.by.equals("gradleProperty"), failed);
        } catch (RuntimeException | LinkageError failure) {
            chosen = Collections.emptyMap();
            modules.forEach(module -> module.unread = "which of its variants is read could not be settled (" + KotlinCompiles.why(failure) + ")");
        }
        for (AndroidVariants module : modules) {
            module.chosen = chosen.get(module.path());
        }
    }

    /** What asks for a variant: the workspace, else what the Kotlin server goes by, in its order; null where nothing does. What is no name is not said again. */
    private static VariantChoice.Asked asked(Project root) {
        String wrong = System.getProperty(UNREAD), name = System.getProperty(REQUESTED);
        if (wrong != null || name != null) {
            return new VariantChoice.Asked(wrong != null ? null : name, "request", wrong);
        }
        String[][] places = {{"gradleProperty", root.getProviders().gradleProperty(PREFERRED).getOrNull()}, {"systemProperty", System.getProperty(PREFERRED)},
                {"environment", root.getProviders().environmentVariable(PREFERRED_THERE).getOrNull()}};
        for (String[] place : places) {
            if (place[1] != null && !place[1].trim().isEmpty()) {
                String said = place[1].trim();
                return VariantChoice.isName(said) ? new VariantChoice.Asked(said, place[0], null)
                        : new VariantChoice.Asked(null, place[0], "what is asked for is no variant's name" + VariantChoice.words(place[0]));
            }
        }
        return null;
    }

    @Override
    public String path() {
        return project.getPath();
    }

    @Override
    public boolean application() {
        return application;
    }

    @Override
    public Set<String> variants() {
        return variants.keySet();
    }

    @Override
    public String unread() {
        return unread;
    }

    @Override
    public Set<String> uses(boolean tests) throws Exception {
        Set<String> used = new LinkedHashSet<>();
        if (unread != null || variants.isEmpty()) {
            // Whatever it says anywhere, as nothing tells which is a variant's.
            for (Configuration configuration : tests ? Collections.<Configuration>emptyList() : project.getConfigurations()) {
                used(configuration.getDependencies(), used);
            }
            return used;
        }
        for (Object variant : variants.values()) {
            for (Configuration configuration : compiles(variant, tests)) {
                used(configuration.getAllDependencies(), used);
            }
        }
        return used;
    }

    private static void used(Collection<Dependency> dependencies, Set<String> to) throws Exception {
        for (Dependency dependency : dependencies) {
            if (dependency instanceof ProjectDependency) {
                // The project itself is told by an older Gradle alone, the path by a newer.
                to.add(String.valueOf(KotlinCompiles.method(dependency, "getPath") != null ? KotlinCompiles.get(dependency, "getPath")
                        : KotlinCompiles.get(KotlinCompiles.get(dependency, "getDependencyProject"), "getPath")));
            }
        }
    }

    /** What a variant's own sources are compiled with, or those of its tests and test fixtures. */
    private static List<Configuration> compiles(Object variant, boolean tests) throws Exception {
        if (!tests) {
            return Collections.singletonList((Configuration) KotlinCompiles.get(variant, "getCompileConfiguration"));
        }
        List<Configuration> all = new ArrayList<>();
        for (Object nested : (Iterable<?>) KotlinCompiles.get(variant, "getNestedComponents")) {
            all.add((Configuration) KotlinCompiles.get(nested, "getCompileConfiguration"));
        }
        return all;
    }

    /** It is asked of a copy, so that the build's own can still be changed. */
    @Override
    public Map<String, String> resolved(String variant, boolean tests) throws Exception {
        Map<String, String> found = new LinkedHashMap<>();
        String build = WayfarerModelBuilder.buildPath(project);
        for (Configuration compile : compiles(variants.get(variant), tests)) {
            Set<ResolvedComponentResult> all = StateLock.holding(project, () -> compile.copyRecursive().getIncoming().getResolutionResult().getAllComponents());
            for (ResolvedComponentResult component : all) {
                if (!(component.getId() instanceof ProjectComponentIdentifier) || !build.equals(WayfarerModelBuilder.buildPath((ProjectComponentIdentifier) component.getId()))) {
                    continue;
                }
                String path = ((ProjectComponentIdentifier) component.getId()).getProjectPath();
                AndroidVariants module = path.equals(project.getPath()) ? null : of(project.project(path));
                if (module == null) {
                    continue;
                }
                Set<String> named = new LinkedHashSet<>();
                for (ResolvedVariantResult one : component.getVariants()) {
                    named.add(module.variantOf(one, "", "TestFixtures"));
                }
                String its = named.size() == 1 ? named.iterator().next() : null;
                // Of its tests' several compiles one may have another: then it is not known.
                found.merge(path, its == null ? "" : its, (one, other) -> one.equals(other) ? one : "");
            }
        }
        found.replaceAll((path, its) -> its.isEmpty() ? null : its);
        return found;
    }

    /** The variant that made what Gradle resolved, by its attributes and capabilities; null for none, and for several. {@code of} is what of the variant's it may be: itself (""), or its test fixtures. */
    String variantOf(ResolvedVariantResult resolved, String... of) {
        Set<String> found = new LinkedHashSet<>();
        for (String variant : variants.keySet()) {
            for (String part : of) {
                for (String elements : Arrays.asList("ApiElements", "RuntimeElements")) {
                    Configuration given = project.getConfigurations().getNames().contains(variant + part + elements) ? project.getConfigurations().findByName(variant + part + elements) : null;
                    if (given != null && ResolvedVariants.isOf(resolved, project, given)) {
                        found.add(variant);
                    }
                }
            }
        }
        return found.size() == 1 ? found.iterator().next() : null;
    }

    private static final Pattern PLATFORM = Pattern.compile("Failed to find target with hash string '([\\w.:+ -]+)'");

    /** The platform's classes, asked for by themselves: without an SDK all else can still be read. Why they are not there is said in words of this class's. */
    private void boot() {
        if (components == null) {
            unknown = "this version of the Android plugin does not tell it";
            return;
        }
        Object given;
        try {
            given = KotlinCompiles.get(components, "getSdkComponents");
        } catch (Exception | LinkageError failure) {
            unknown = "the Android plugin does not tell its SDK (" + KotlinCompiles.why(failure) + ")";
            return;
        }
        try {
            Object folder = ((Provider<?>) KotlinCompiles.get(given, "getSdkDirectory")).getOrNull();
            // To all but the first who asks the plugin names a folder that is not there.
            sdk = folder == null || !((FileSystemLocation) folder).getAsFile().isDirectory() ? null : ((FileSystemLocation) folder).getAsFile().getAbsolutePath();
        } catch (Exception | LinkageError failure) {
            String said = lacking(failure);
            unknown = said != null ? said : "the SDK's folder could not be read (" + KotlinCompiles.why(failure) + ")";
            if (said == null) {
                lost.put("sdk", "it could not be read (" + KotlinCompiles.why(failure) + ")");
            }
            return;
        }
        String lacks = lacks();
        if (lacks != null) {
            unknown = lacks;
            return;
        }
        try {
            List<String> files = new ArrayList<>();
            for (Object file : (Iterable<?>) ((Provider<?>) KotlinCompiles.get(given, "getBootClasspath")).get()) {
                files.add((file instanceof File ? (File) file : ((FileSystemLocation) file).getAsFile()).getAbsolutePath());
            }
            boot = files.isEmpty() ? null : files;
            unknown = files.isEmpty() ? "the Android plugin gives none" : null;
        } catch (Exception | LinkageError failure) {
            String said = lacking(failure);
            unknown = said != null ? said : "it could not be read (" + KotlinCompiles.why(failure) + ")";
        }
    }

    /** What the Android plugin says is lacking, in words of this class's; null for anything else. */
    private String lacking(Throwable failure) {
        for (Throwable cause = failure; cause != null && cause != cause.getCause(); cause = cause.getCause()) {
            String message = String.valueOf(cause.getMessage());
            Matcher platform = PLATFORM.matcher(message);
            if (message.contains("SDK location not found")) {
                return "no Android SDK is found: set ANDROID_HOME, or sdk.dir in local.properties";
            } else if (platform.find()) {
                return "the Android SDK" + (sdk == null ? "" : " in " + sdk) + " lacks the platform " + platform.group(1);
            }
        }
        return null;
    }

    /**
     * What of the SDK is not there for the platform's classes to be read. Asked of them, the plugin would fetch it, under a licence once
     * accepted, unless the build says otherwise; and an import installs nothing. So the folders are looked for first. Null where all is there.
     */
    private String lacks() {
        if (sdk == null) {
            return "no Android SDK is found: set ANDROID_HOME, or sdk.dir in local.properties";
        }
        List<String> platforms;
        String tools;
        try {
            Object android = project.getExtensions().getByName("android");
            platforms = platforms(android);
            tools = KotlinCompiles.method(android, "getBuildToolsVersion") == null ? null : (String) KotlinCompiles.get(android, "getBuildToolsVersion");
        } catch (Exception | LinkageError failure) {
            return "which platform of the Android SDK it is compiled with could not be read (" + KotlinCompiles.why(failure) + "), so it is not asked for";
        }
        if (platforms.isEmpty()) {
            return "the build does not say which platform of the Android SDK it is compiled with";
        }
        if (platforms.stream().noneMatch(name -> new File(sdk, "platforms/" + name + "/android.jar").isFile())) {
            return "the Android SDK in " + sdk + " lacks the platform " + platforms.get(0);
        }
        return tools == null || tools.isEmpty() || new File(sdk, "build-tools/" + tools).isDirectory() ? null : "the Android SDK in " + sdk + " lacks the build tools " + tools;
    }

    /** What the folder of the platform it is compiled with may be called: of 37 either android-37 or android-37.0. */
    private static List<String> platforms(Object android) throws Exception {
        Object[] said = new Object[4];
        String[] getters = {"getCompileSdk", "getCompileSdkPreview", "getCompileSdkMinor", "getCompileSdkExtension"};
        for (int at = 0; at < getters.length; at++) {
            said[at] = KotlinCompiles.method(android, getters[at]) == null ? null : KotlinCompiles.get(android, getters[at]);
        }
        if (said[1] != null) {
            return Collections.singletonList("android-" + said[1]);
        }
        if (said[0] == null) {
            return Collections.emptyList();
        }
        String name = "android-" + said[0], extension = said[3] == null ? "" : "-ext" + said[3];
        return said[2] == null || said[2].equals(0) ? Arrays.asList(name + extension, name + ".0" + extension) : Collections.singletonList(name + "." + said[2] + extension);
    }

    /** The selected variant, as the Android plugin has it; null for none. */
    Object variant() {
        return chosen == null || chosen.variant == null ? null : variants.get(chosen.variant);
    }

    String selected() {
        return chosen == null ? null : chosen.variant;
    }

    /** What the answer says of the module's variants. */
    Map<String, Object> told(Problems problems) {
        Map<String, Object> told = new LinkedHashMap<>();
        String version = null;
        try {
            Object plugin = KotlinCompiles.get(components, "getPluginVersion");
            Object word = KotlinCompiles.method(plugin, "getVersion") == null ? plugin : KotlinCompiles.get(plugin, "getVersion");
            version = String.valueOf(word).replace("Android Gradle Plugin version ", "");
        } catch (KotlinCompiles.Absent older) {
            lost.put("pluginVersion", "this version of the Android plugin does not tell it");
        } catch (Exception | LinkageError failure) {
            lost.put("pluginVersion", "it could not be read (" + KotlinCompiles.why(failure) + ")");
        }
        String unselected = chosen == null ? unread != null ? unread : "its variants were not asked for" : chosen.unselected;
        told.put("pluginVersion", version);
        told.put("variants", new ArrayList<>(variants.keySet()));
        told.put("selected", selected());
        told.put("selectedBy", chosen == null ? null : chosen.by);
        told.put("asked", chosen == null ? null : chosen.asked);
        told.put("unselected", unselected);
        told.put("absent", chosen != null && chosen.absent);
        told.put("sdk", sdk);
        told.put("bootClasspath", boot);
        told.put("unknown", unknown);
        told.put("unread", lost.isEmpty() ? null : lost);
        if (unselected != null) {
            problems.add(unselected);
        }
        if (chosen != null) {
            chosen.notes.forEach(problems::add);
        }
        if (unknown != null) {
            problems.add("the boot classpath of Android is not known: " + unknown);
        }
        lost.forEach((what, why) -> problems.add("the " + (what.equals("sdk") ? "SDK" : "plugin version") + " of Android: " + why));
        return told;
    }
}
