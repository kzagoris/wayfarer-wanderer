using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A project of Gradle's and one of Maven's that say the same of the same Kotlin: a module that uses another of Kotlin and one of Java, tests of
/// its internals, a library for tests, one to run with and one to compile with, a compiler plugin, an opt-in, an argument and a folder a build generates.
/// Gradle's has two more sets, one the build has made main's friend and one it has not. Each file has an error whatever model it is read by, so that a
/// file with none was not looked at. Each evaluation of either leaves a trace: Gradle's settings write a line, and Maven's asks a repository of
/// the test's own for the newest of a snapshot.</summary>
internal static class KotlinExportProjects
{
    public const string GradleKotlin = "2.4.20", MavenKotlin = "2.2.20";

    public const string Main = "app/src/main/kotlin/app/Main.kt", Test = "app/src/test/kotlin/app/MainTest.kt", Extra = "app/src/extra/kotlin/extra/Extra.kt",
        Friendly = "app/src/friendly/kotlin/friendly/Friendly.kt", Settings = "evaluated.txt";

    /// <summary>What is wrong in the main code: another module's internals, the tests' library, a type, a class not generated yet, and a library only run with.</summary>
    public static readonly KotlinProblem[] MainErrors = [new(9, Forbidden), new(10, Unknown), new(11, WrongType), new(12, Unknown), new(13, Unknown)],
        TestErrors = [new(5, Forbidden)], ExtraErrors = [new(3, Forbidden)], FriendlyErrors = [new(4, WrongType)];

    /// <summary>What the server calls an internal declaration that is out of reach, a name it does not know, a value of another type, and a class
    /// that is not open.</summary>
    public const string Forbidden = "INVISIBLE_REFERENCE", Unknown = "UNRESOLVED_REFERENCE", WrongType = "INITIALIZER_TYPE_MISMATCH", Final = "FINAL_SUPERTYPE";

    private const string Dependency = "org.apache.commons:commons-text:1.12.0";

    public static string Generated(string root, string system) => Path.GetFullPath(Path.Combine(root, "app", system == "gradle" ? "build/generated/probe" : "target/generated-sources/probe"));

    /// <summary>A disposable project, in a folder with a space and letters beyond ASCII in its name.</summary>
    /// <param name="system"><c>gradle</c> or <c>maven</c>.</param>
    /// <param name="counted">The repository Maven's asks at each evaluation.</param>
    /// <param name="name">What its folder's name begins with.</param>
    public static string Create(string system, KotlinCountedRepository counted, string name = "wayfarer κοτλίν ü ")
    {
        string root = TestFolders.Create(name);
        string from = WorkspaceImportTests.FixtureFolder(system);
        foreach (string file in system == "gradle" ? new[] { "gradlew", "gradlew.bat", "gradle/wrapper/gradle-wrapper.jar", "gradle/wrapper/gradle-wrapper.properties" } : ["mvnw", "mvnw.cmd", ".mvn/wrapper/maven-wrapper.properties"])
        {
            string to = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(from, file), to);
        }
        Sources(root);
        if (system == "gradle") Gradle(root);
        else Maven(root, counted.Url);
        return root;
    }

    /// <summary>Has the main code use the library that only the tests had, or no longer.</summary>
    public static void UseText(string root, string system, bool use)
    {
        string file = Path.Combine(root, system == "gradle" ? "app/build.gradle.kts" : "app/pom.xml"), text = File.ReadAllText(file);
        string test = system == "gradle" ? $"testImplementation(\"{Dependency}\")" : "<version>1.12.0</version><scope>test</scope>";
        string main = system == "gradle" ? $"implementation(\"{Dependency}\")" : "<version>1.12.0</version><scope>compile</scope>";
        Assert.Contains(use ? test : main, text, StringComparison.Ordinal);
        File.WriteAllText(file, text.Replace(use ? test : main, use ? main : test, StringComparison.Ordinal));
    }

    /// <summary>Has the app's Kotlin compiled with an option that changes no answer, so that its model is another.</summary>
    public static void OneMoreOptIn(string root, string system)
    {
        bool isGradle = system == "gradle";
        string file = Path.Combine(root, isGradle ? "app/build.gradle.kts" : "app/pom.xml"), text = File.ReadAllText(file), had = isGradle ? "optIn.add(\"app.Careful\");" : "<arg>-opt-in=app.Careful</arg>";
        Assert.Contains(had, text, StringComparison.Ordinal);
        File.WriteAllText(file, text.Replace(had, had + (isGradle ? " optIn.add(\"kotlin.ExperimentalStdlibApi\");" : "<arg>-opt-in=kotlin.ExperimentalStdlibApi</arg>"), StringComparison.Ordinal));
    }

    private static void Sources(string root)
    {
        Write(root, "plain/src/main/java/plain/Greeting.java", "package plain;\n\npublic class Greeting {\n    public static String message(String to) { return to; }\n}\n");
        Write(root, "lib/src/main/kotlin/lib/Lib.kt", "package lib\n\nclass Pub\ninternal class Hidden\n");
        Write(root, Main, """
            package app

            annotation class Open
            @Open class Base
            class Derived : Base()
            internal class Secret
            fun use(): lib.Pub = lib.Pub()
            fun java(): String = plain.Greeting.message("x")
            internal val other: lib.Hidden? = null
            val tested = org.apache.commons.text.WordUtils.capitalize("a")
            val wrong: Int = "text"
            internal val made: Made? = null
            val running = org.apache.commons.io.FilenameUtils.getName("a")
            val provided = org.apache.commons.lang3.StringUtils.upperCase("a")
            context(text: StringBuilder) fun contextual() { text.append("a") }
            @RequiresOptIn annotation class Careful
            @Careful fun risky() = 1
            fun calls() = risky()

            """);
        Write(root, Test, """
            package app

            internal val secret = Secret()
            val words = org.apache.commons.text.WordUtils.capitalize("a")
            internal val hidden: lib.Hidden? = null

            """);
    }

    private static void Gradle(string root)
    {
        const string Java17 = "tasks.withType<JavaCompile>().configureEach { options.release = 17 }\nkotlin { compilerOptions { jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17 } }\n";
        Write(root, Extra, "package extra\n\ninternal val secret = app.Secret()\nval open = app.Base()\n");
        Write(root, Friendly, "package friendly\n\ninternal val secret = app.Secret()\nval wrong: Int = \"text\"\n");
        Write(root, "settings.gradle.kts", $$"""
            pluginManagement { repositories { gradlePluginPortal(); mavenCentral() } }
            dependencyResolutionManagement { repositories { mavenCentral() } }
            rootDir.resolve("{{Settings}}").appendText("once\n")
            rootProject.name = "kt"
            include("lib", "app", "plain")

            """);
        Write(root, "plain/build.gradle.kts", "plugins { `java-library` }\ntasks.withType<JavaCompile>().configureEach { options.release = 17 }\n");
        Write(root, "lib/build.gradle.kts", $"plugins {{ kotlin(\"jvm\") version \"{GradleKotlin}\" }}\n{Java17}");
        Write(root, "app/build.gradle.kts", $$"""
            plugins { kotlin("jvm") version "{{GradleKotlin}}"; kotlin("plugin.allopen") version "{{GradleKotlin}}" }
            allOpen { annotation("app.Open") }
            val extra by sourceSets.creating
            val friendly by sourceSets.creating
            dependencies {
                implementation(project(":lib"))
                implementation(project(":plain"))
                testImplementation("{{Dependency}}")
                runtimeOnly("commons-io:commons-io:2.16.1")
                compileOnly("org.apache.commons:commons-lang3:3.17.0")
                "extraImplementation"(sourceSets.main.get().output)
            }
            val generate by tasks.registering {
                val folder = layout.buildDirectory.dir("generated/probe")
                outputs.dir(folder)
                doLast { folder.get().file("Made.kt").asFile.writeText("package app\n\nclass Made\n") }
            }
            kotlin {
                compilerOptions { optIn.add("app.Careful"); freeCompilerArgs.add("-Xcontext-parameters") }
                target.compilations["friendly"].associateWith(target.compilations["main"])
                sourceSets["main"].kotlin.srcDir(generate)
            }
            {{Java17}}
            """);
    }

    private static void Maven(string root, string repository)
    {
        static string Pom(string artifact, string body, bool isRoot = false) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\">\n<modelVersion>4.0.0</modelVersion>\n"
            + (isRoot ? "<groupId>example</groupId><version>1</version><packaging>pom</packaging>" : "<parent><groupId>example</groupId><artifactId>kt</artifactId><version>1</version></parent>")
            + $"\n<artifactId>{artifact}</artifactId>\n{body}\n</project>\n";
        static string On(string group, string artifact, string version, string scope = "compile") => $"<dependency><groupId>{group}</groupId><artifactId>{artifact}</artifactId><version>{version}</version><scope>{scope}</scope></dependency>\n";
        static string Goal(string goal, params string[] folders) => $"<execution><id>{goal}</id><goals><goal>{goal}</goal></goals><configuration><sourceDirs>{string.Concat(folders.Select(folder => $"<sourceDir>{folder}</sourceDir>"))}</sourceDirs></configuration></execution>\n";
        static string Plugin(string goals, string more = "") => $"<build><plugins><plugin><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-plugin</artifactId><version>${{kotlin.version}}</version>\n<executions>{goals}</executions>\n{more}</plugin></plugins></build>";
        string stdlib = On("org.jetbrains.kotlin", "kotlin-stdlib", "${kotlin.version}");
        const string Sources = "${project.basedir}/src/";
        Write(root, "pom.xml", Pom("kt", $"<modules><module>plain</module><module>lib</module><module>app</module></modules>\n<properties><maven.compiler.release>17</maven.compiler.release><kotlin.version>{MavenKotlin}</kotlin.version></properties>\n"
            + $"<repositories><repository><id>counted</id><url>{repository}</url><releases><enabled>false</enabled></releases><snapshots><enabled>true</enabled><updatePolicy>always</updatePolicy></snapshots></repository></repositories>", isRoot: true));
        Write(root, "plain/pom.xml", Pom("plain", $"<dependencies>{On(KotlinCountedRepository.Group, KotlinCountedRepository.Artifact, KotlinCountedRepository.Version, "provided")}</dependencies>"));
        Write(root, "lib/pom.xml", Pom("lib", $"<dependencies>{stdlib}</dependencies>\n" + Plugin(Goal("compile", Sources + "main/kotlin"))));
        Write(root, "app/pom.xml", Pom("app", $"<dependencies>{stdlib}{On("example", "lib", "1")}{On("example", "plain", "1")}{On("org.apache.commons", "commons-text", "1.12.0", "test")}{On("commons-io", "commons-io", "2.16.1", "runtime")}"
            + $"{On("org.apache.commons", "commons-lang3", "3.17.0", "provided")}</dependencies>\n"
            + Plugin(Goal("compile", Sources + "main/kotlin", "${project.build.directory}/generated-sources/probe") + Goal("test-compile", Sources + "test/kotlin"),
                "<configuration><jvmTarget>17</jvmTarget><args><arg>-Xcontext-parameters</arg><arg>-opt-in=app.Careful</arg></args><compilerPlugins><plugin>all-open</plugin></compilerPlugins>"
                + "<pluginOptions><option>all-open:annotation=app.Open</option></pluginOptions></configuration>\n"
                + "<dependencies><dependency><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-allopen</artifactId><version>${kotlin.version}</version></dependency></dependencies>\n")));
    }

    private static void Write(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>What the server wrote of a project, with nothing of this machine in it: jars and klibs by what they are (<see cref="Artifact"/>), those of sources and documentation,
    /// which it may lack, left out, and no JDK's name or folder. What is in the project, and in an Android SDK, is where it is there.</summary>
    /// <param name="root">The project's folder, for where the server has not put its own word for it.</param>
    public static JsonNode Sanitized(string exported, string? root = null)
    {
        Regex? own = root is null ? null : new(Regex.Escape(PathNames.Slashed(root)).Replace("/", @"[/\\]", StringComparison.Ordinal) + @"[/\\]?", RegexOptions.IgnoreCase);
        JsonNode whole = JsonNode.Parse(exported)!;
        Clean(whole);
        foreach (JsonNode? sdk in whole["sdks"]!.AsArray()) (sdk!["name"], sdk["homePath"], sdk["version"]) = ("<JDK>", "<JDK>", "<version>");
        foreach (JsonNode? on in whole["modules"]!.AsArray().SelectMany(module => module!["dependencies"]!.AsArray()))
            if (on!["type"]!.GetValue<string>() == "sdk") on["name"] = "<JDK>";
        foreach (JsonNode? library in whole["libraries"]!.AsArray()) library!["roots"]!.AsArray().RemoveAll(at => at!["type"] is not null);
        return whole;

        void Clean(JsonNode? node)
        {
            if (node is JsonObject named) foreach (string key in named.Select(pair => pair.Key).ToArray())
            {
                if (Named(named[key]) is { } jar) named[key] = jar;
                else Clean(named[key]);
            }
            else if (node is JsonArray list) for (int at = 0; at < list.Count; at++)
            {
                if (Named(list[at]) is { } jar) list[at] = jar;
                else Clean(list[at]);
            }
        }
        string? Named(JsonNode? value)
        {
            if (value is not JsonValue text || !text.TryGetValue(out string? path)) return null;
            // A compiler's settings: JSON in a string, after the letter of whose they are.
            if (path is ['J' or 'M' or 'S' or 'W', '{', ..])
            {
                JsonNode compiler = JsonNode.Parse(path[1..])!;
                Clean(compiler);
                return path[0] + compiler.ToJsonString();
            }
            if (own is not null) path = own.Replace(path, "<WORKSPACE>/");
            if (path.Contains("<WORKSPACE>", StringComparison.Ordinal)) return PathNames.Slashed(path);
            path = path.Replace('\\', '/');
            if (Regex.Match(path, "/(?:Android/)?Sdk/((?:platforms|build-tools)/.*)$", RegexOptions.IgnoreCase) is { Success: true } sdk) return "<SDK>/" + sdk.Groups[1].Value;
            if (Regex.IsMatch(path, "/transforms/[0-9a-f]{32}/") && path.EndsWith("jdkImage", StringComparison.Ordinal)) return "<JDK-IMAGE>";
            return Regex.IsMatch(path, @"^([A-Za-z]:|<[A-Z_]+>|/).*\.(jar|klib)$") ? Artifact(path) : null;
        }
    }

    /// <summary>Which jar or klib one outside the project is, whatever machine it is on: by the coordinates that Gradle's cache or Maven's repository has it under, or by the
    /// folder that Gradle unpacked an archive to. One by its name alone may be any: every Android library's is <c>classes.jar</c>. As it is where it was told so already.</summary>
    private static string Artifact(string path)
    {
        path = PathNames.Slashed(path);
        if (path.StartsWith("<JAR>/", StringComparison.Ordinal)) return path;
        if (Regex.Match(path, "/files-[0-9.]+/([^/]+)/([^/]+)/([^/]+)/[0-9a-f]+/([^/]+)$") is { Success: true } gradle) return $"<JAR>/{gradle.Groups[1]}:{gradle.Groups[2]}:{gradle.Groups[3]}/{gradle.Groups[4]}";
        if (Regex.Match(path, "(?:/[.]m2/repository|^<MAVEN_REPO(?:SITORY)?>)/(.+)/([^/]+)/([^/]+)/([^/]+)$") is { Success: true } maven) return $"<JAR>/{maven.Groups[1].Value.Replace('/', '.')}:{maven.Groups[2]}:{maven.Groups[3]}/{maven.Groups[4]}";
        return "<JAR>/" + (Regex.Match(path, "/transforms/[0-9a-f]{32}/(?:transformed/)?(.+)$") is { Success: true } made ? made.Groups[1].Value : path.Split('/')[^1]);
    }

    /// <summary>What a workspace in the server's format says, in words that are the same whoever wrote it and in its own order: of each module its fields by
    /// name, and what is of the workspace whole under <see cref="Whole"/>. A module of Maven's in the server's own export has main code and tests: it is
    /// told as the two that Wayfarer makes of it, each with what the one says of its folders, and nothing it does not say.</summary>
    public static SortedDictionary<(string Module, string Field), string> Described(JsonNode whole, string root, bool isFolded)
    {
        SortedDictionary<(string, string), string> told = [];
        Dictionary<string, string> jars = Of(whole, "libraries").ToDictionary(library => Text(library["name"]),
            library => string.Join('+', Of(library, "roots").Where(at => at["type"] is null).Select(at => Placed(Text(at["path"])))));
        string At(string path) => PathNames.Slashed(path).Replace("<WORKSPACE>/", "", StringComparison.Ordinal).Replace(PathNames.Slashed(root) + "/", "", StringComparison.Ordinal);
        // A library's file is where it is in the project or the SDK, and of any other what it is: a name that follows of its coordinates is not said again.
        string Placed(string path) => At(path) is var at && at != PathNames.Slashed(path) || at.StartsWith("<SDK>/", StringComparison.Ordinal) ? at
            : Regex.Match(at, "/Sdk/((?:platforms|build-tools)/.*)$", RegexOptions.IgnoreCase) is { Success: true } sdk ? "<SDK>/" + sdk.Groups[1].Value
            : Artifact(at)["<JAR>/".Length..] is var jar && Regex.Match(jar, "^([^:/]+):([^:/]+):([^:/]+)/(.+)[.](?:jar|klib)$") is { Success: true } known && known.Groups[4].Value == $"{known.Groups[2]}-{known.Groups[3]}" ? jar[..jar.IndexOf('/', StringComparison.Ordinal)] : jar;
        // The name of Gradle's root project is not in Wayfarer's ids of its modules.
        string Named(string module) => isFolded ? module + ".main" : Builds.FirstOrDefault(build => module.StartsWith(build + ".", StringComparison.Ordinal)) is { } build ? module[(build.Length + 1)..] : module;
        string Inside(JsonNode? value) => Builds.Aggregate(value?.ToJsonString(Plain) ?? "null", (text, build) => text.Replace($"\"{build}.", "\"", StringComparison.Ordinal)).Replace("<WORKSPACE>/", "", StringComparison.Ordinal);
        string Keys(IEnumerable<JsonNode> nodes) => string.Join(' ', nodes.SelectMany(node => node.AsObject().Where(pair => pair.Value is not null).Select(pair => pair.Key)).Distinct().Order(StringComparer.Ordinal));
        void Add(string module, string field, IEnumerable<string> values) => told.Add((module, field), string.Join(" | ", values));

        JsonNode[] modules = Of(whole, "modules"), kotlins = Of(whole, "kotlinSettings"), javas = Of(whole, "javaSettings");
        Add(Whole, "keys", [Keys([whole])]);
        Add(Whole, "keys of a module", [Keys(modules)]);
        Add(Whole, "keys of a library", [Keys(Of(whole, "libraries"))]);
        Add(Whole, "keys of Java's settings", [Keys(javas)]);
        Add(Whole, "types of libraries", Of(whole, "libraries").Select(library => library["type"]?.GetValue<string>() ?? "none").Distinct().Order(StringComparer.Ordinal));
        Add(Whole, "libraries", jars.Values.Order(StringComparer.Ordinal));
        Add(Whole, "JDKs", Of(whole, "sdks").Select(sdk => $"{sdk["type"]} for {modules.Count(module => Of(module, "dependencies").Any(on => Text(on["type"]) == "sdk" && Text(on["name"]) == Text(sdk["name"])))} modules"));
        foreach (JsonNode module in modules)
        {
            string name = Text(module["name"]);
            JsonNode[] roots = [.. Of(module, "contentRoots").SelectMany(content => Of(content, "sourceRoots"))];
            JsonNode? kotlin = kotlins.SingleOrDefault(settings => Text(settings["module"]) == name), java = javas.SingleOrDefault(settings => Text(settings["module"]) == name);
            foreach (bool? isTest in isFolded && roots.Length > 0 ? new bool?[] { false, true } : [null])
            {
                string of = isTest is null ? isFolded ? name : Named(name) : $"{name}.{(isTest.Value ? "test" : "main")}";
                bool Own(JsonNode at) => isTest is null || Text(at["type"]).StartsWith("java-test", StringComparison.Ordinal) == isTest;
                Add(of, "folders", roots.Where(Own).Select(at => $"{At(Text(at["path"]))} {at["type"]}{(at["generated"]?.GetValue<bool>() == true ? " generated" : "")}"));
                Add(of, "uses", Of(module, "dependencies").Where(on => isTest != false || on["scope"]?.GetValue<string>() != "test").Select(on => Text(on["type"]) switch
                {
                    "sdk" => "JDK",
                    "moduleSource" => "itself",
                    "module" => $"{Named(Text(on["name"]))} {on["scope"]}{Exported(on)}",
                    _ => $"{jars[Text(on["name"])]} {on["scope"]}{Exported(on)}",
                }));
                if (java is not null)
                {
                    Add(of, "Java", [Text(java["languageLevelId"]), $"inherited output {java["inheritedCompilerOutput"]}", $"excluded output {java["excludeOutput"]}", $"manifest {java["manifestAttributes"]!.AsObject().Count}"]);
                    if (java["compilerArguments"] is not null) Add(of, "Java's arguments", Of(java, "compilerArguments").Select(Text));
                    Add(of, "outputs", Of(java, isTest == true ? "compilerOutputsForTests" : "compilerOutputs").Select(output => At(Text(output))));
                }
                if (kotlin is null) continue;
                JsonNode compiler = JsonNode.Parse(Text(kotlin["compilerArguments"])[1..])!;
                // Of a plain module the letter is J, and there is nothing beside what follows.
                string[] beside = [.. compiler.AsObject().Where(pair => !Compiled.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {Inside(pair.Value)}")];
                if (Text(kotlin["compilerArguments"])[0] is var letter && (letter != 'J' || beside.Length > 0)) Add(of, "compiler", beside.Prepend(letter.ToString()));
                foreach (string setting in new[] { "languageVersion", "apiVersion", "jvmTarget" }) Add(of, setting, [compiler[setting]?.GetValue<string>() ?? "-"]);
                foreach (string setting in new[] { "pluginOptions", "optIn" }) Add(of, setting, Of(compiler, setting).Select(Text));
                Add(of, "pluginClasspaths", Of(compiler, "pluginClasspaths").Select(jar => PathNames.Slashed(Text(jar)).Split('/')[^1]));
                HashSet<string> tests = [.. roots.Where(at => !Own(at)).Select(at => Text(at["path"]))];
                Add(of, "Kotlin's folders", Of(kotlin, "sourceRoots").Select(Text).Where(path => !tests.Contains(path)).Select(At));
                Add(of, "platform", [kotlin["targetPlatform"]?.GetValue<string>() ?? "-"]);
                Add(of, "arguments", [kotlin["additionalArguments"]?.GetValue<string>() ?? "-"]);
                Add(of, "is of tests", [kotlin["isTestModule"]!.ToJsonString()]);
                Add(of, "sees the internals of", Of(kotlin, "additionalVisibleModuleNames").Select(friend => Named(Text(friend))).Order(StringComparer.Ordinal)); // Who they are counts, and in no order: the server's is another in each version.
                Add(of, "Kotlin", kotlin.AsObject().Where(pair => !Told.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {Inside(pair.Value)}"));
            }
        }
        return told;

        static JsonNode[] Of(JsonNode node, string list) => [.. (node[list]?.AsArray() ?? []).Select(one => one!)];
        static string Text(JsonNode? node) => node!.GetValue<string>();
        static string Exported(JsonNode on) => on["exported"] is null && on["isExported"] is null ? "" : " exported";
    }

    public const string Whole = "(the workspace)";

    /// <summary>What the root projects of the builds that were exported are called.</summary>
    private static readonly string[] Builds = ["kt", "multiplatform-fixture", "android-fixture"];

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What of the compiler's settings is described by itself.</summary>
    private static readonly HashSet<string> Compiled = ["languageVersion", "apiVersion", "jvmTarget", "pluginOptions", "pluginClasspaths", "optIn"];

    /// <summary>Compares every field of every module, in its order, with an export of the server's own that is kept: each difference there is is one that is
    /// expected, with what either has, so that one more, one fewer or another order fails.</summary>
    /// <param name="kept">Its name among the kept.</param>
    public static void HasOnly((string Module, string Field, string? Theirs, string? Ours, string Why)[] named, string kept, KotlinProjection made, string root, bool isFolded = false)
    {
        JsonNode theirs = JsonNode.Parse(File.ReadAllText(Kept(kept)))!, ours = JsonSerializer.SerializeToNode(made.Workspace, KotlinWorkspace.Json)!;
        var (their, our) = (Described(theirs, root, isFolded), Described(ours, root, isFolded: false));
        // What is not there is no source folder of the one's, and awaited by the other.
        string[] awaited = [.. made.Awaited.Select(one => PathNames.Slashed(Path.GetRelativePath(root, one.Path)))];
        const string Absent = "folders that are not there";
        their.Add((Whole, Absent), string.Join(" | ", theirs["modules"]!.AsArray().SelectMany(module => module!["contentRoots"]!.AsArray()).SelectMany(content => content!["sourceRoots"]?.AsArray() ?? [])
            .Select(at => at!["path"]!.GetValue<string>().Replace("<WORKSPACE>/", "", StringComparison.Ordinal)).Where(path => !Directory.Exists(Path.Combine(root, path))).Order(StringComparer.Ordinal)));
        our.Add((Whole, Absent), string.Join(" | ", awaited.Order(StringComparer.Ordinal)));
        Assert.All(awaited, folder => Assert.False(Path.Exists(Path.Combine(root, folder))));
        Difference[] differences = [.. their.Keys.Union(our.Keys).Order().Select(key => new Difference(key.Module, key.Field, their.GetValueOrDefault(key), our.GetValueOrDefault(key))).Where(one => one.Theirs != one.Ours)];
        Difference[] expected = [.. named.Select(one => new Difference(one.Module, one.Field, one.Theirs, one.Ours)).OrderBy(one => (one.Module, one.Field))];
        static string Shown(string? of) => of is null ? "null" : $"\"{of.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        void Tell(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
        foreach (Difference one in differences.Except(expected)) Tell($"        (\"{one.Module}\", \"{one.Field}\", {Shown(one.Theirs)}, {Shown(one.Ours)}, \"\"),");
        foreach (Difference one in expected.Except(differences)) Tell($"no longer: {one.Module} {one.Field}");
        foreach (KotlinGap gap in made.Gaps) Tell($"gap {gap}");
        Assert.Equal(expected, differences);
    }

    /// <summary>One field of one module that the server's own export has otherwise than Wayfarer's; null for one that has no such module.</summary>
    private sealed record Difference(string Module, string Field, string? Theirs, string? Ours);

    public static string Kept(string export) => Path.Combine(Repo.Root, "tests", "fixtures", "jvm", "kotlin-export", export + ".json");

    /// <summary>What a server writes of a project now that it has imported it by itself, as the kept are: left in the tests' results too.</summary>
    public static async Task<(string Raw, string Text)> ExportedAsync(KotlinModelServer server, string root, string name, CancellationToken cancel)
    {
        // It writes into the folder it is given, which is a disposable copy.
        await server.Client.RequestAsync("workspace/executeCommand", new { command = "exportWorkspace", arguments = new[] { root } }, cancel);
        string raw = await File.ReadAllTextAsync(Path.Combine(root, KotlinWorkspaceExport.FileName), cancel);
        string text = Sanitized(raw, root).ToJsonString(new JsonSerializerOptions(Plain) { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
        await File.WriteAllTextAsync(Path.Combine(Repo.Root, "artifacts", "test-results", $"kotlin-export-{name}.json"), text, cancel);
        return (raw, text);
    }

    /// <summary>What of the Kotlin settings is described by itself, and the two that are names of the module.</summary>
    private static readonly HashSet<string> Told = ["compilerArguments", "sourceRoots", "targetPlatform", "additionalArguments", "isTestModule", "additionalVisibleModuleNames", "module", "externalProjectId"];
}

/// <summary>A repository on this machine that has one snapshot, and counts how often it is asked which is the newest: once for each evaluation of a
/// Maven build that uses it, by whoever evaluates it. What Maven keeps of it goes with it.</summary>
internal sealed class KotlinCountedRepository : IDisposable
{
    public const string Group = "wayfarer.counted", Artifact = "probe", Version = "1-SNAPSHOT";

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly Task serving;
    private int asked;

    public KotlinCountedRepository()
    {
        listener.Start();
        serving = ServeAsync();
    }

    public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

    public int Asked => Volatile.Read(ref asked);

    private async Task ServeAsync()
    {
        using MemoryStream jar = new();
        using (ZipArchive zip = new(jar, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("probe.txt");
        try
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                try { await AnswerAsync(client.GetStream(), jar.ToArray()); }
                catch (IOException) { }
            }
        }
        catch (Exception ended) when (ended is SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    private async Task AnswerAsync(NetworkStream stream, byte[] jar)
    {
        using StreamReader said = new(stream, leaveOpen: true);
        string path = (await said.ReadLineAsync() ?? "").Split(' ') is [_, var named, ..] ? named : "";
        while (await said.ReadLineAsync() is { Length: > 0 }) { }
        string file = path[(path.LastIndexOf('/') + 1)..];
        const string Name = $"<groupId>{Group}</groupId><artifactId>{Artifact}</artifactId><version>{Version}</version>";
        byte[]? body = file switch
        {
            "maven-metadata.xml" when path.Contains($"/{Version}/", StringComparison.Ordinal) => Encoding.UTF8.GetBytes($"<metadata modelVersion=\"1.1.0\">{Name}<versioning><snapshot><timestamp>20260101.000000</timestamp><buildNumber>1</buildNumber></snapshot><lastUpdated>20260101000000</lastUpdated></versioning></metadata>"),
            _ when file.EndsWith(".pom", StringComparison.Ordinal) => Encoding.UTF8.GetBytes($"<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>{Name}</project>"),
            _ when file.EndsWith(".jar", StringComparison.Ordinal) && !file.Contains("-sources", StringComparison.Ordinal) && !file.Contains("-javadoc", StringComparison.Ordinal) => jar,
            _ => null,
        };
        if (file == "maven-metadata.xml" && body is not null) Interlocked.Increment(ref asked);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(body is null ? "404 Not Found" : "200 OK")}\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(body ?? []);
    }

    public void Dispose()
    {
        listener.Stop();
        serving.Wait(TimeSpan.FromSeconds(10));
        string kept = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository", "wayfarer", "counted");
        try
        {
            if (!Directory.Exists(kept)) return;
            Directory.Delete(kept, recursive: true);
            if (Path.GetDirectoryName(kept) is { } group && !Directory.EnumerateFileSystemEntries(group).Any()) Directory.Delete(group);
        }
        catch (IOException)
        {
            // A daemon that evaluated the build holds the jar a moment longer: the next test's clean-up takes it.
        }
    }
}

/// <summary>An error of a file: its line, and what the server calls it.</summary>
internal readonly record struct KotlinProblem(int Line, string Code)
{
    public override string ToString() => $"{Line} {Code}";
}
