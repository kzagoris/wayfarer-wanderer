package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

/**
 * IntelliJ's Kotlin settings: the project's, a facet's own in both forms IntelliJ has written, and which of them a module has. The forms
 * are those of its own classes (CompilerArgumentsSerializerV5, FacetSerializationKt and BaseKotlinCompilerSettings of IntelliJ 271).
 */
class IdeaKotlinTest {
    private static final String PROJECT = """
            <project version="4">
              <component name="Kotlin2JvmCompilerArguments"><option name="jvmTarget" value="17" /></component>
              <component name="Kotlin2JsCompilerArguments"><option name="moduleKind" value="umd" /></component>
              <component name="KotlinCommonCompilerArguments"><option name="apiVersion" value="2.1" /><option name="languageVersion" value="2.2" /></component>
              <component name="KotlinCompilerSettings"><option name="additionalArguments" value="-Xcontext-parameters  -Xfriend-paths=&quot;$MODULE_DIR$/a b&quot; -opt-in a.A -opt-in a.A" /></component>
              <component name="KotlinJpsPluginSettings"><option name="version" value="2.2.20" /></component>
            </project>
            """;

    /** What the project says of all its modules, with a facet that takes it and without one. What it does not say is not there. */
    @Test
    void theProjectsSettingsAreAModulesWithoutItsOwn(@TempDir Path root) throws IOException {
        Files.createDirectories(root.resolve(".idea"));
        Files.writeString(root.resolve(".idea/kotlinc.xml"), PROJECT);
        Map<String, Protocol.BuildTarget> targets = targets(root, Map.of("own", "<configuration version=\"5\" platform=\"JVM 17\" useProjectSettings=\"true\"><compilerArguments>"
                + "<stringArguments><stringArg name=\"jvmTarget\" arg=\"11\" /></stringArguments></compilerArguments></configuration>", "bare", ""));
        for (String module : List.of("own", "bare")) {
            Protocol.Compilation main = kotlin(targets, module, "main"), test = kotlin(targets, module, "test");
            String folder = root.resolve(module).toString();
            assertNull(main.unknown());
            Protocol.KotlinCompiler kotlin = main.kotlin();
            assertEquals(List.of("2.2.20", "2.2", "2.1", "17"), List.of(kotlin.pluginVersion(), kotlin.languageVersion(), kotlin.apiVersion(), kotlin.jvmTarget()));
            assertEquals(List.of("-Xcontext-parameters", "-Xfriend-paths=\"" + folder + "/a b\"", "-opt-in", "a.A", "-opt-in", "a.A"), kotlin.arguments());
            assertEquals("declared", kotlin.origin());
            assertEquals(Map.of("javaOutputs", "effective"), kotlin.origins());
            for (Object absent : new Object[] {kotlin.optIn(), kotlin.moduleName(), kotlin.noJdk(), kotlin.pluginClasspath(), kotlin.pluginOptions(), kotlin.friends(), kotlin.generated()}) {
                assertNull(absent);
            }
            assertEquals(List.of(new Protocol.Friend(root.resolve("out/production/" + module).toString(), Protocol.Reference.to(module + "/" + module + ".iml", "main"))), test.kotlin().friends());
            assertEquals("inferred", test.kotlin().origins().get("friends"));
            assertEquals(List.of(root.resolve("out/test/" + module).toString()), test.kotlin().javaOutputs());
        }
    }

    /** A facet of its own settings has nothing of the project's, in the form of options and in that of lists by type. */
    @Test
    void aFacetsOwnSettingsAreReadInBothForms(@TempDir Path root) throws IOException {
        Files.createDirectories(root.resolve(".idea"));
        Files.writeString(root.resolve(".idea/kotlinc.xml"), PROJECT);
        String older = """
                <configuration version="3" platform="JVM 1.8" useProjectSettings="false">
                  <compilerSettings><option name="additionalArguments" value="" /></compilerSettings>
                  <compilerArguments>
                    <option name="jvmTarget" value="1.8" /><option name="progressiveMode" value="true" /><option name="jvmDefault" value="all" />
                    <option name="optIn"><array /></option>
                    <option name="pluginClasspaths"><array><option value="$PROJECT_DIR$/b.jar" /><option value="$PROJECT_DIR$/a.jar" /></array></option>
                    <option name="pluginOptions"><array><option value="plugin:x.y:key=a=b:c" /><option value="plugin:x.y:key=" /></array></option>
                  </compilerArguments>
                </configuration>""";
        String newer = """
                <configuration version="5" platform="JVM 1.8" allPlatforms="JVM [1.8]" useProjectSettings="false">
                  <compilerSettings><option name="additionalArguments" value="" /></compilerSettings>
                  <compilerArguments>
                    <stringArguments><stringArg name="jvmTarget" arg="1.8" /><stringArg name="jvmDefaultStable" arg="enable" /><stringArg name="jvmDefault" arg="all" /></stringArguments>
                    <flagArguments><flagArg name="progressiveMode" arg="true" /></flagArguments>
                    <arrayArguments>
                      <arrayArg name="optIn" />
                      <arrayArg name="pluginClasspaths"><args><arg>$PROJECT_DIR$/b.jar</arg><arg>$PROJECT_DIR$/a.jar</arg></args></arrayArg>
                      <arrayArg name="pluginOptions"><args><arg>plugin:x.y:key=a=b:c</arg><arg>plugin:x.y:key=</arg></args></arrayArg>
                    </arrayArguments>
                    <freeArgs><freeArg>-Xfoo</freeArg></freeArgs>
                    <internalArgs><internalArg>-XXLanguage:+Bar</internalArg></internalArgs>
                  </compilerArguments>
                </configuration>""";
        Map<String, Protocol.BuildTarget> targets = targets(root, Map.of("older", older, "newer", newer));
        for (String module : List.of("older", "newer")) {
            Protocol.KotlinCompiler kotlin = kotlin(targets, module, "main").kotlin();
            assertEquals("1.8", kotlin.jvmTarget());
            assertNull(kotlin.languageVersion());
            assertEquals(true, kotlin.progressive());
            assertEquals(module.equals("older") ? "all" : "enable", kotlin.jvmDefault());
            assertEquals(List.of(), kotlin.optIn());
            assertEquals(module.equals("older") ? List.of() : List.of("-Xfoo", "-XXLanguage:+Bar"), kotlin.arguments());
            assertEquals(List.of(root + "/b.jar", root + "/a.jar"), kotlin.pluginClasspath());
            assertEquals(List.of(new Protocol.PluginOption("x.y", "key", "a=b:c"), new Protocol.PluginOption("x.y", "key", "")), kotlin.pluginOptions());
        }
    }

    /** What cannot be read is told by the option's name and why, in no word of the build's, and the other settings stand. */
    @Test
    void whatCannotBeReadIsToldWithWhy(@TempDir Path root) throws IOException {
        String facet = "<configuration version=\"5\" useProjectSettings=\"false\"><compilerSettings><option name=\"additionalArguments\" value=\"%s\" /></compilerSettings>"
                + "<compilerArguments><stringArguments><stringArg name=\"jvmTarget\" arg=\"17\" />%s</stringArguments>%s</compilerArguments></configuration>";
        Map<String, String[]> cases = new java.util.LinkedHashMap<>();
        cases.put("unset", new String[] {"-Xplugin=$NOBODY$/x.jar", "", "", "arguments", "its arguments could not be read, as path variable NOBODY is not set"});
        // Between two dollars, and no name of a variable of IntelliJ's: a part of a secret.
        cases.put("dollars", new String[] {"-Xfoo=pa$hunter2$ss", "", "", "arguments", "its arguments could not be read, as a path variable is not set"});
        cases.put("option", new String[] {"", "", "<arrayArguments><arrayArg name=\"pluginOptions\"><args><arg>password=hunter2</arg></args></arrayArg></arrayArguments>", "pluginOptions",
                "its pluginOptions have one that is not plugin:id:key=value"});
        cases.put("nested", new String[] {"", "", "<arrayArguments><arrayArg name=\"optIn\"><args>hunter2</args></arrayArg></arrayArguments>", "optIn", "its optIn is not in a form that is known"});
        cases.put("flag", new String[] {"", "", "<flagArguments><flagArg name=\"noJdk\" arg=\"hunter2\" /></flagArguments>", "noJdk", "its noJdk is neither true nor false"});
        cases.put("empty", new String[] {"", "", "<flagArguments><flagArg name=\"noJdk\" arg=\"\" /></flagArguments>", "noJdk", "its noJdk is neither true nor false"});
        cases.put("word", new String[] {"", "<stringArg name=\"moduleName\" />", "", "moduleName", "its moduleName is not in a form that is known"});
        cases.put("list", new String[] {"", "<stringArg name=\"optIn\" arg=\"hunter2\" />", "", "optIn", "its optIn is not in a form that is known"});
        cases.put("many", new String[] {"", "", "<arrayArguments><arrayArg name=\"optIn\"><args>" + "<arg>a</arg>".repeat(Protocol.MOST_ENTRIES + 1) + "</args></arrayArg></arrayArguments>", "optIn",
                "its optIn has more than 2000 entries, which is not read"});
        cases.put("long", new String[] {"-a ".repeat(Protocol.MOST_ENTRIES + 1), "", "", "arguments", "its arguments has more than 2000 entries, which is not read"});
        Map<String, String> facets = new java.util.LinkedHashMap<>();
        cases.forEach((name, of) -> facets.put(name, facet.formatted(of[0], of[1], of[2])));
        Map<String, Protocol.BuildTarget> targets = targets(root, facets);
        cases.forEach((name, of) -> {
            Protocol.Compilation main = kotlin(targets, name, "main");
            assertEquals(of[4], main.unknown(), name);
            assertEquals("unknown", main.kotlin().origins().get(of[3]), name);
            assertEquals("17", main.kotlin().jvmTarget(), name);
        });
        // A setting written as IntelliJ writes one that is null is not there.
        assertNull(kotlin(targets(root, Map.of("null", "<configuration version=\"4\" useProjectSettings=\"false\"><compilerArguments><option name=\"jvmTarget\" /></compilerArguments></configuration>")),
                "null", "main").kotlin().jvmTarget());
    }

    /** A facet as a whole: of another platform, of a form of IntelliJ's that is not read, or one that says nothing the project does not. */
    @Test
    void aFacetThatIsNotReadSaysWhich(@TempDir Path root) throws IOException {
        Files.createDirectories(root.resolve(".idea"));
        Files.writeString(root.resolve(".idea/kotlinc.xml"), PROJECT);
        Map<String, Protocol.BuildTarget> targets = targets(root, Map.of(
                "script", "<configuration version=\"5\" platform=\"JavaScript \" allPlatforms=\"JS []\" useProjectSettings=\"false\" />",
                "first", "<configuration version=\"1\"><option name=\"useProjectSettings\" value=\"false\" /></configuration>",
                "newest", "<configuration version=\"6\" useProjectSettings=\"false\" />",
                "maybe", "<configuration version=\"5\" useProjectSettings=\"hunter2\" />",
                "friendly", "<configuration version=\"5\" useProjectSettings=\"true\"><additionalVisibleModuleNames><friend>bare</friend></additionalVisibleModuleNames></configuration>",
                "bare", "<configuration />"));
        Map<String, String> why = Map.of("script", "its Kotlin facet is not for the JVM", "first", "its Kotlin facet is of an older form, which is not read",
                "newest", "its Kotlin facet is of a form that is not known", "maybe", "its Kotlin facet does not say whether it has settings of its own");
        why.forEach((module, said) -> {
            assertNull(kotlin(targets, module, "main").kotlin(), module);
            assertEquals(said, kotlin(targets, module, "main").unknown(), module);
        });
        assertEquals("its friends are of modules its Kotlin facet names, which is not read", kotlin(targets, "friendly", "test").unknown());
        assertEquals("17", kotlin(targets, "bare", "main").kotlin().jvmTarget());
    }

    /** The version is of the settings that are for it alone, wherever else in the file one is named; and a file that cannot be read leaves what is of it unread. */
    @Test
    void theProjectsFileIsReadForWhatItIsFor(@TempDir Path root) throws IOException {
        Files.createDirectories(root.resolve(".idea"));
        String own = "<configuration version=\"5\" useProjectSettings=\"false\"><compilerArguments><stringArguments><stringArg name=\"jvmTarget\" arg=\"11\" /></stringArguments></compilerArguments></configuration>";
        for (String[] of : new String[][] {
            {"<project version=\"4\"><component name=\"Kotlin2JsCompilerArguments\"><option name=\"version\" value=\"9.9\" /></component>"
                    + "<component name=\"KotlinJpsPluginSettings\"><option name=\"version\" value=\"2.4.21\" /></component></project>", "2.4.21", null, null},
            {"<project version=\"4\"><component name=\"Kotlin2JsCompilerArguments\"><option name=\"version\" value=\"9.9\" /></component></project>", null, null, null},
            {"<project hunter2", null, "its pluginVersion could not be read", "the project's Kotlin settings, .idea/kotlinc.xml, could not be read"},
            {"<project><!--" + "x".repeat(IdeaEvaluator.LONGEST_XML) + "--></project>", null, "its pluginVersion could not be read", "the project's Kotlin settings, .idea/kotlinc.xml, could not be read"}}) {
            Files.writeString(root.resolve(".idea/kotlinc.xml"), of[0]);
            Map<String, Protocol.BuildTarget> targets = targets(root, Map.of("own", own, "bare", ""));
            Protocol.Compilation main = kotlin(targets, "own", "main"), bare = kotlin(targets, "bare", "main");
            assertEquals(of[1], main.kotlin().pluginVersion());
            assertEquals("11", main.kotlin().jvmTarget());
            assertEquals(of[2], main.unknown());
            assertEquals(of[3], bare.unknown());
            assertEquals(of[3] == null, bare.kotlin() != null);
        }
    }

    /** Two modules of one name, and two that write to one folder: a test's friend is its own module's main, by which module that is. */
    @Test
    void aTestsFriendIsItsOwnModulesMain(@TempDir Path root) throws IOException {
        String sources = "<sourceFolder url=\"file://$MODULE_DIR$/src/%s\" isTestSource=\"%s\" type=\"kotlin-%s\" />";
        for (String module : List.of("one/core.iml", "two/core.iml", "three/app.iml")) {
            Path iml = root.resolve(module);
            Files.createDirectories(iml.getParent());
            Files.writeString(iml, "<module type=\"JAVA_MODULE\" version=\"4\"><component name=\"NewModuleRootManager\" inherit-compiler-output=\"" + !module.startsWith("three") + "\">"
                    + (module.startsWith("three") ? "<output url=\"file://$PROJECT_DIR$/out/production/core\" />" : "") + "<content url=\"file://$MODULE_DIR$\">"
                    + sources.formatted("main", "false", "source") + sources.formatted("test", "true", "test") + "</content></component></module>");
        }
        IdeaProjectsTest.idea(root, "one/core.iml", "two/core.iml", "three/app.iml");
        List<Protocol.BuildTarget> targets = new IdeaEvaluator().evaluate(root, new Protocol.ImportParams(root.toString(), 1, null, null, List.of(), null, List.of())).targets();
        String shared = root.resolve("out/production/core").toString();
        assertEquals(List.of("one/core.iml", "two/core.iml", "three/app.iml").stream().map(path -> List.of(new Protocol.Friend(shared, Protocol.Reference.to(path, "main")))).toList(),
                targets.stream().map(target -> target.compilations().stream().filter(one -> one.name().equals("kotlin:test")).findFirst().orElseThrow().kotlin().friends()).toList());
    }

    /** A module file longer than is read is that module's problem: the others are read, and what depends on it says so. */
    @Test
    void aFileTooLongIsAProblemOfItsModuleAlone(@TempDir Path root) throws IOException {
        IdeaProjectsTest.idea(root, "big/big.iml", "app/app.iml", "small/small.iml");
        IdeaProjectsTest.module(root.resolve("app"), "app", "<orderEntry type=\"module\" module-name=\"big\" />\n");
        IdeaProjectsTest.module(root.resolve("small"), "small", "");
        Files.createDirectories(root.resolve("big"));
        Files.writeString(root.resolve("big/big.iml"), "<module type=\"JAVA_MODULE\"><!--" + "x".repeat(IdeaEvaluator.LONGEST_XML) + "--></module>");
        Protocol.ImportParams params = new Protocol.ImportParams(root.toString(), 1, null, null, List.of(), null, List.of());
        List<Protocol.BuildTarget> targets = new IdeaEvaluator().evaluate(root, params).targets();
        assertEquals(List.of("big", "app", "small"), targets.stream().map(Protocol.BuildTarget::id).toList());
        assertEquals(root.resolve("big/big.iml") + " is longer than 8 MB, and is not read", targets.get(0).problem());
        assertEquals(List.of(), targets.get(0).sourceSets());
        assertEquals(List.of(Protocol.DependencyModule.unresolved(null, "module big could not be read")), targets.get(1).sourceSets().get(0).dependencyModules().get("compile"));
        assertNull(targets.get(2).problem());
        // The project's own settings and a library's too, which every module then says.
        Files.writeString(root.resolve(".idea/misc.xml"), "<project><!--" + "x".repeat(IdeaEvaluator.LONGEST_XML) + "--></project>");
        assertEquals(root.resolve(".idea").resolve("misc.xml") + " is longer than 8 MB, and is not read", new IdeaEvaluator().evaluate(root, params).targets().get(2).problem());
    }

    @Test
    void aLineOfArgumentsIsTakenApartAtItsSpacesButInQuotes() {
        assertEquals(List.of(), IdeaKotlin.split("  "));
        assertEquals(List.of("-a", "b c", "-d=\"e f\"", "g"), IdeaKotlin.split("-a \"b c\"  -d=\"e f\" g"));
    }

    private static Map<String, Protocol.BuildTarget> targets(Path root, Map<String, String> facets) throws IOException {
        IdeaProjectsTest.idea(root, facets.keySet().stream().map(name -> name + "/" + name + ".iml").toArray(String[]::new));
        for (Map.Entry<String, String> facet : facets.entrySet()) {
            Path dir = root.resolve(facet.getKey()), iml = dir.resolve(facet.getKey() + ".iml");
            IdeaProjectsTest.module(dir, facet.getKey(), "");
            Files.writeString(iml, Files.readString(iml).replace("</module>",
                    "<component name=\"FacetManager\"><facet type=\"kotlin-language\" name=\"Kotlin\">" + facet.getValue() + "</facet></component></module>"));
        }
        return new IdeaEvaluator().evaluate(root, new Protocol.ImportParams(root.toString(), 1, null, null, List.of(), null, List.of())).targets().stream()
                .collect(java.util.stream.Collectors.toMap(Protocol.BuildTarget::id, target -> target));
    }

    private static Protocol.Compilation kotlin(Map<String, Protocol.BuildTarget> targets, String module, String set) {
        return targets.get(module).compilations().stream().filter(one -> one.name().equals("kotlin:" + set)).findFirst().orElseThrow();
    }
}
